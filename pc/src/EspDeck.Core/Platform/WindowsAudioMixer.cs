using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using EspDeck.Core.Profiles;

namespace EspDeck.Core.Platform;

/// <summary>Volume des applications par les sessions audio de Windows (celles du mélangeur de volume).</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsAudioMixer : IAudioMixer
{
    private readonly Dictionary<uint, (string Name, string Title)> _names = []; // par processus : lire son nom coûte cher

    public IReadOnlyList<AudioApp> Apps()
    {
        lock (_names)
        {
            return Sessions().GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => Summary(g.ToList()))
                .OrderBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
    }

    public AudioApp? Change(AppVolumeAction action)
    {
        lock (_names)
        {
            var sessions = Sessions().Where(s => string.Equals(s.Name, action.App.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (sessions.Count == 0) return null;
            var before = Summary(sessions);
            var context = Guid.Empty;
            foreach (var s in sessions)
            {
                if (action.Command == VolumeCommand.Mute) s.Volume.SetMute(!before.Muted, ref context);
                else
                {
                    s.Volume.SetMasterVolume(AudioLevels.Apply(action, before.Volume) / 100f, ref context);
                    // Monter le son d'une application coupée la rétablit, comme dans le mélangeur de Windows
                    if (action.Command == VolumeCommand.Up && before.Muted) s.Volume.SetMute(false, ref context);
                }
            }
            return Summary(sessions);
        }
    }

    private sealed record Session(string Name, string Title, ISimpleAudioVolume Volume);

    private static AudioApp Summary(List<Session> sessions)
    {
        float volume = 0;
        bool muted = true;
        foreach (var s in sessions)
        {
            s.Volume.GetMasterVolume(out float v);
            s.Volume.GetMute(out bool m);
            volume = Math.Max(volume, v);
            muted &= m;
        }
        return new AudioApp(sessions[0].Name, sessions[0].Title, (int)Math.Round(volume * 100), muted);
    }

    // Sessions de toutes les sorties audio actives (casque, haut-parleurs…), sauf les sons système
    private List<Session> Sessions()
    {
        var sessions = new List<Session>();
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        enumerator.EnumAudioEndpoints(EDataFlow.Render, DeviceStateActive, out var devices);
        devices.GetCount(out uint count);
        var seen = new HashSet<uint>();
        for (uint i = 0; i < count; i++)
        {
            devices.Item(i, out var device);
            var iid = typeof(IAudioSessionManager2).GUID;
            device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object manager);
            ((IAudioSessionManager2)manager).GetSessionEnumerator(out var list);
            list.GetCount(out int n);
            for (int j = 0; j < n; j++)
            {
                list.GetSession(j, out var control);
                var control2 = (IAudioSessionControl2)control;
                if (control2.IsSystemSoundsSession() == 0) continue;
                control2.GetProcessId(out uint pid);
                if (pid == 0 || NameOf(pid) is not { } name) continue;
                sessions.Add(new Session(name.Name, name.Title, (ISimpleAudioVolume)control));
                seen.Add(pid);
            }
        }
        foreach (var pid in _names.Keys.Except(seen).ToList()) _names.Remove(pid);
        return sessions;
    }

    private (string Name, string Title)? NameOf(uint pid)
    {
        if (_names.TryGetValue(pid, out var known)) return known;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            string name = process.ProcessName, title = name;
            try
            {
                if (process.MainModule?.FileVersionInfo.FileDescription is { Length: > 0 and < 40 } description) title = description;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                // programme lancé en administrateur : on garde son nom
            }
            return _names[pid] = (name, title);
        }
        catch (ArgumentException)
        {
            return null; // processus terminé
        }
    }

    private const uint DeviceStateActive = 1;
    private const int ClsCtxAll = 0x17;

    private enum EDataFlow { Render = 0 }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, uint stateMask, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        // Méthodes d'IAudioSessionManager, inutilisées mais à leur place dans la table
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, uint flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, uint flags, out IntPtr volume);
        void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, ref Guid context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, ref Guid context);
        [PreserveSig] int GetGroupingParam(out Guid param);
        [PreserveSig] int SetGroupingParam(ref Guid param, ref Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
        // IAudioSessionControl2
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        void GetProcessId(out uint pid);
        /// <summary>0 (S_OK) pour les sons système.</summary>
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        void SetMasterVolume(float level, ref Guid context);
        void GetMasterVolume(out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
