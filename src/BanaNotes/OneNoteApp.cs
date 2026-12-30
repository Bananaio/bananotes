using System.Runtime.InteropServices;

namespace BanaNotes;

/// <summary>
/// The interface that the OneNote desktop app offers to other programs on the same PC. Only the order and the types
/// of the methods matter here, so the ones BanaNotes never calls are placeholders.
/// https://learn.microsoft.com/office/client-developer/onenote/application-interface-onenote
/// </summary>
[ComImport, Guid("452AC71A-B655-4967-A208-A4CC39DD7949"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IOneNote
{
    void GetHierarchy(string start, int scope, out string xml, int schema);
    void UpdateHierarchy(string xml, int schema);
    void OpenHierarchy(string path, string relativeTo, out string id, int createAs);
    void DeleteHierarchy(string id, DateTime expected, bool forever);
    void CreateNewPage(string section, out string page, int style);
    void CloseNotebook(string id, bool force);
    void GetHierarchyParent(string id, out string parent);
    void GetPageContent(string page, out string xml, int info, int schema);
    void UpdatePageContent(string xml, DateTime expected, int schema, bool force);
    void GetBinaryPageContent(string page, string callback, out string base64);
    void DeletePageContent(string page, string item, DateTime expected, bool force);
    void NavigateTo(string id, string item, bool newWindow);
    void NavigateToUrl(string url, bool newWindow);
    void Publish(string id, string file, int format, string exporter);
    void OpenPackage(string package, string folder, out string path);
}

/// <summary>Calls OneNote and starts it when needed. It runs as its own program, so it can be busy or refuse.</summary>
internal sealed class OneNoteApp : IDisposable
{
    private const int Current = 2;
    /// <summary>What OneNote expects for "no particular date".</summary>
    private static readonly DateTime NoDate = new(1899, 12, 30);
    public const string Space = "http://schemas.microsoft.com/office/onenote/2013/onenote";

    private readonly object _app;
    private IOneNote On => (IOneNote)_app;

    public static bool Installed => Type.GetTypeFromProgID("OneNote.Application") != null;

    public OneNoteApp()
    {
        var t = Type.GetTypeFromProgID("OneNote.Application") ?? throw new OneNoteException("The OneNote desktop app isn't installed on this PC.");
        try { _app = Activator.CreateInstance(t)!; _ = On; }
        catch (Exception e) when (e is COMException or InvalidCastException) { throw new OneNoteException("OneNote couldn't be started. Open it once yourself, then try again.", e); }
    }

    /// <summary>The list of notebooks down to their pages.</summary>
    public string Tree(string start = "") => Call(o => { o.GetHierarchy(start, 4, out var x, Current); return x; });
    /// <summary>A page with its pictures and handwriting.</summary>
    public string Page(string id) => Call(o => { o.GetPageContent(id, out var x, 5, Current); return x; });
    /// <summary>Opens a notebook folder or a section file, making it when it isn't there. 0 only opens, 1 makes a notebook, 3 a section.</summary>
    public string Open(string path, string parent, int make) => Call(o => { o.OpenHierarchy(path.Replace('/', '\\'), parent, out var id, make); return id; });
    public string OpenPackage(string package, string folder)
    {
        var path = Call(o => { o.OpenPackage(package.Replace('/', '\\'), folder.Replace('/', '\\'), out var p); return p; });
        return Open(string.IsNullOrEmpty(path) ? folder : path, "", 0);
    }
    public string NewPage(string section) => Call(o => { o.CreateNewPage(section, out var id, 1); return id; });
    public void Write(string xml) => Call(o => { o.UpdatePageContent(xml, NoDate, Current, true); return 0; });
    public void Rearrange(string xml) => Call(o => { o.UpdateHierarchy(xml, Current); return 0; });
    public void Publish(string id, string file, int format) => Call(o => { o.Publish(id, System.IO.Path.GetFullPath(file), format, ""); return 0; });
    public void Close(string notebook) => Call(o => { o.CloseNotebook(notebook, false); return 0; });
    public void Show(string id) => Call(o => { o.NavigateTo(id, "", false); return 0; });

    private T Call<T>(Func<IOneNote, T> f)
    {
        for (int tries = 0; ; tries++)
        {
            try { return f(On); }
            // Busy: it asks to be called again a little later.
            catch (COMException e) when ((uint)e.HResult is 0x8001010A or 0x80010001 && tries < 40) { Thread.Sleep(250); }
            catch (COMException e) { throw new OneNoteException(Explain(e), e); }
            catch (Exception e) when (e is InvalidCastException or OutOfMemoryException) { throw new OneNoteException("OneNote didn't answer in a way BanaNotes understands.", e); }
        }
    }

    private static string Explain(COMException e) => (uint)e.HResult switch
    {
        0x80042004 or 0x80042005 or 0x80042014 or 0x80042015 => "It is no longer in OneNote.",
        0x8004201B => "The section is locked with a password. Unlock it in OneNote first.",
        0x8004201D => "OneNote hasn't downloaded this yet. Open it in OneNote once, wait until it shows, then try again.",
        0x80042003 or 0x80042006 or 0x80042018 or 0x8004201A => "OneNote can't open or write this file.",
        0x8004201E or 0x8004201F => "This file is from an old OneNote version. Open it in OneNote once, so that it can be converted.",
        0x800706BA or 0x800706BE or 0x80010108 => "OneNote was closed or stopped working. Try again.",
        _ => $"OneNote reported a problem ({e.HResult:X8})."
    };

    public void Dispose() => Marshal.ReleaseComObject(_app);
}

internal sealed class OneNoteException(string message, Exception? inner = null) : Exception(message, inner);
