using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// One window for the source of the .ids (plan, I.26): the Windows open dialog with a "Use this folder" button. A .ids
    /// and Open give the file; the button gives the selected folder, or the folder that is open. Open on a folder always
    /// enters it (Windows), so the folder needs its own button. The WinForms dialogs cannot add a button, so this uses the
    /// shell dialog through COM.
    /// </summary>
    /// <remarks>Public, with public nested types: COM only reaches interfaces visible outside the assembly.</remarks>
    public static class IdsSourcePicker
    {
        private const int UseFolderButton = 1;
        private const int HintText = 2;
        private const int ErrorCancelled = unchecked((int)0x800704C7);

        /// <summary>The chosen file or folder; null when cancelled.</summary>
        public static string? Pick(IWin32Window owner, string initialFolder)
        {
            var dialog = (IFileDialog)new FileOpenDialogCoClass();
            var events = new Events(dialog);
            uint cookie = 0;
            try
            {
                dialog.SetTitle(Tr.T("Fonte dos .ids: um arquivo ou uma pasta"));
                dialog.SetOptions(Fos.ForceFileSystem | Fos.PathMustExist | Fos.FileMustExist | Fos.NoChangeDir);
                var filters = new[]
                {
                    new FilterSpec { Name = Tr.T("Arquivos IDS (*.ids)"), Spec = "*.ids" },
                    new FilterSpec { Name = Tr.T("Todos os arquivos (*.*)"), Spec = "*.*" },
                };
                dialog.SetFileTypes((uint)filters.Length, filters);
                if (initialFolder.Length > 0 && Directory.Exists(initialFolder))
                {
                    var iid = typeof(IShellItem).GUID;
                    if (SHCreateItemFromParsingName(initialFolder, IntPtr.Zero, ref iid, out var folder) == 0)
                        dialog.SetFolder(folder);
                }

                var custom = (IFileDialogCustomize)dialog;
                custom.AddText(HintText, Tr.T("Selecione o .ids ou a pasta."));
                custom.AddPushButton(UseFolderButton, Tr.T("Usar esta pasta"));
                custom.MakeProminent(UseFolderButton);

                dialog.Advise(events, out cookie);
                int result = dialog.Show(owner.Handle);
                if (events.Folder != null) return events.Folder;
                if (result != 0) return null;
                dialog.GetResult(out var item);
                return PathOf(item);
            }
            finally
            {
                if (cookie != 0) dialog.Unadvise(cookie);
                Marshal.FinalReleaseComObject(dialog);
            }
        }

        private static string? PathOf(IShellItem? item)
        {
            if (item == null) return null;
            try
            {
                item.GetDisplayName(SigdnFileSysPath, out string path);
                return path;
            }
            catch (COMException)
            {
                return null; // not a file system item (a library, "This PC")
            }
        }

        private const uint SigdnFileSysPath = 0x80058000;

        /// <summary>Answers the "Use this folder" button.</summary>
        [ComVisible(true)]
        [ClassInterface(ClassInterfaceType.None)]
        public sealed class Events : IFileDialogEvents, IFileDialogControlEvents
        {
            private readonly IFileDialog _dialog;

            public Events(IFileDialog dialog) => _dialog = dialog;

            public string? Folder { get; private set; }

            public void OnButtonClicked(IFileDialogCustomize customize, int control)
            {
                if (control != UseFolderButton) return;
                string? folder = null;
                try
                {
                    // the folder selected in the list; a file selected or nothing: the folder that is open
                    _dialog.GetCurrentSelection(out var selected);
                    string? path = PathOf(selected);
                    if (path != null && Directory.Exists(path)) folder = path;
                }
                catch (COMException)
                {
                    // nothing selected
                }

                if (folder == null)
                {
                    try
                    {
                        _dialog.GetFolder(out var open);
                        folder = PathOf(open);
                    }
                    catch (COMException)
                    {
                        folder = null;
                    }
                }

                if (folder == null || !Directory.Exists(folder)) return; // "This PC" or a library: stays open
                Folder = folder;
                _dialog.Close(ErrorCancelled);
            }

            public int OnFileOk(IFileDialog dialog) => 0;
            public int OnFolderChanging(IFileDialog dialog, IShellItem folder) => 0;
            public int OnFolderChange(IFileDialog dialog) => 0;
            public int OnSelectionChange(IFileDialog dialog) => 0;
            public int OnShareViolation(IFileDialog dialog, IShellItem item, out int response) { response = 0; return 0; }
            public int OnTypeChange(IFileDialog dialog) => 0;
            public int OnOverwrite(IFileDialog dialog, IShellItem item, out int response) { response = 0; return 0; }
            public void OnItemSelected(IFileDialogCustomize customize, int control, int item) { }
            public void OnCheckButtonToggled(IFileDialogCustomize customize, int control, bool state) { }
            public void OnControlActivating(IFileDialogCustomize customize, int control) { }
        }

        // ---- shell interop (shobjidl.h; the order of the methods is the order of the vtable) ----

        private static class Fos
        {
            public const uint NoChangeDir = 0x8;
            public const uint ForceFileSystem = 0x40;
            public const uint PathMustExist = 0x800;
            public const uint FileMustExist = 0x1000;
        }

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        public class FileOpenDialogCoClass
        {
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct FilterSpec
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string Name;
            [MarshalAs(UnmanagedType.LPWStr)] public string Spec;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid riid, out IShellItem item);

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint count, [MarshalAs(UnmanagedType.LPArray)] FilterSpec[] filters);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IFileDialogEvents events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem folder);
            void SetFolder(IShellItem folder);
            void GetFolder(out IShellItem folder);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
            void AddPlace(IShellItem item, int place);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
            void Close(int result);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr filter);
        }

        [ComImport, Guid("e6fdd21a-163f-4975-9c8c-a69f1ba37034"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IFileDialogCustomize
        {
            void EnableOpenDropDown(int control);
            void AddMenu(int control, [MarshalAs(UnmanagedType.LPWStr)] string label);
            void AddPushButton(int control, [MarshalAs(UnmanagedType.LPWStr)] string label);
            void AddComboBox(int control);
            void AddRadioButtonList(int control);
            void AddCheckButton(int control, [MarshalAs(UnmanagedType.LPWStr)] string label, bool check);
            void AddEditBox(int control, [MarshalAs(UnmanagedType.LPWStr)] string text);
            void AddSeparator(int control);
            void AddText(int control, [MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetControlLabel(int control, [MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetControlState(int control, out int state);
            void SetControlState(int control, int state);
            void GetEditBoxText(int control, out IntPtr text);
            void SetEditBoxText(int control, [MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetCheckButtonState(int control, out bool check);
            void SetCheckButtonState(int control, bool check);
            void AddControlItem(int control, int item, [MarshalAs(UnmanagedType.LPWStr)] string label);
            void RemoveControlItem(int control, int item);
            void RemoveAllControlItems(int control);
            void GetControlItemState(int control, int item, out int state);
            void SetControlItemState(int control, int item, int state);
            void GetSelectedControlItem(int control, out int item);
            void SetSelectedControlItem(int control, int item);
            void StartVisualGroup(int control, [MarshalAs(UnmanagedType.LPWStr)] string label);
            void EndVisualGroup();
            void MakeProminent(int control);
            void SetControlItemText(int control, int item, [MarshalAs(UnmanagedType.LPWStr)] string label);
        }

        [ComImport, Guid("973510db-7d7f-452b-8975-74a85828d354"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IFileDialogEvents
        {
            [PreserveSig] int OnFileOk(IFileDialog dialog);
            [PreserveSig] int OnFolderChanging(IFileDialog dialog, IShellItem folder);
            [PreserveSig] int OnFolderChange(IFileDialog dialog);
            [PreserveSig] int OnSelectionChange(IFileDialog dialog);
            [PreserveSig] int OnShareViolation(IFileDialog dialog, IShellItem item, out int response);
            [PreserveSig] int OnTypeChange(IFileDialog dialog);
            [PreserveSig] int OnOverwrite(IFileDialog dialog, IShellItem item, out int response);
        }

        [ComImport, Guid("36116642-D713-4b97-9B83-7484A9D00433"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IFileDialogControlEvents
        {
            void OnItemSelected(IFileDialogCustomize customize, int control, int item);
            void OnButtonClicked(IFileDialogCustomize customize, int control);
            void OnCheckButtonToggled(IFileDialogCustomize customize, int control, bool state);
            void OnControlActivating(IFileDialogCustomize customize, int control);
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellItem
        {
            void BindToHandler(IntPtr bindContext, ref Guid handler, ref Guid riid, out IntPtr result);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
            void GetAttributes(uint mask, out uint attributes);
            void Compare(IShellItem other, uint hint, out int order);
        }
    }
}
