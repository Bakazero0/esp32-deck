using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace EspDeck.Core.Platform;

/// <summary>
/// Ouvre un nouveau mail dans la messagerie installée (Outlook, Thunderbird…), avec une pièce jointe, par
/// l'interface MAPI de Windows. La personne relit et envoie elle-même.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsMail
{
    /// <returns>False si aucune messagerie ne prend en charge MAPI (messagerie dans le navigateur, par exemple).</returns>
    public static bool Compose(string to, string subject, string body, string attachment)
    {
        int result = -1;
        // MAPI demande un thread à appartement unique ; la fenêtre du mail est modale sur ce thread
        var thread = new Thread(() => result = Send(to, subject, body, attachment)) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result is SuccessSuccess or UserAbort;
    }

    private const int SuccessSuccess = 0;
    private const int UserAbort = 1;
    private const int MapiLogonUi = 0x1;
    private const int MapiDialog = 0x8;
    private const int MapiTo = 1;

    private static int Send(string to, string subject, string body, string attachment)
    {
        var recipient = new MapiRecipDesc { RecipClass = MapiTo, Name = to, Address = "SMTP:" + to };
        var file = new MapiFileDesc { Position = -1, Path = attachment, Name = Path.GetFileName(attachment) };
        IntPtr recipients = Marshal.AllocHGlobal(Marshal.SizeOf<MapiRecipDesc>());
        IntPtr files = Marshal.AllocHGlobal(Marshal.SizeOf<MapiFileDesc>());
        try
        {
            Marshal.StructureToPtr(recipient, recipients, false);
            Marshal.StructureToPtr(file, files, false);
            var message = new MapiMessage
            {
                Subject = subject, NoteText = body, RecipCount = 1, Recips = recipients, FileCount = 1, Files = files,
            };
            return MAPISendMail(IntPtr.Zero, IntPtr.Zero, message, MapiLogonUi | MapiDialog, 0);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or SEHException)
        {
            return -1;
        }
        finally
        {
            Marshal.DestroyStructure<MapiRecipDesc>(recipients);
            Marshal.DestroyStructure<MapiFileDesc>(files);
            Marshal.FreeHGlobal(recipients);
            Marshal.FreeHGlobal(files);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private sealed class MapiMessage
    {
        public int Reserved;
        public string? Subject;
        public string? NoteText;
        public string? MessageType;
        public string? DateReceived;
        public string? ConversationId;
        public int Flags;
        public IntPtr Originator;
        public int RecipCount;
        public IntPtr Recips;
        public int FileCount;
        public IntPtr Files;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct MapiRecipDesc
    {
        public int Reserved;
        public int RecipClass;
        public string? Name;
        public string? Address;
        public int EidSize;
        public IntPtr EntryId;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct MapiFileDesc
    {
        public int Reserved;
        public int Flags;
        public int Position;
        public string? Path;
        public string? Name;
        public IntPtr Type;
    }

    [DllImport("mapi32.dll", CharSet = CharSet.Ansi)]
    private static extern int MAPISendMail(IntPtr session, IntPtr hwnd, MapiMessage message, int flags, int reserved);
}
