using Microsoft.UI.Windowing;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Text;
using Microsoft.UI;
using Windows.UI.WindowManagement;
using Microsoft.UI.Xaml;

namespace AppGroup {
    public class EditGroupHelper {
        // The edit UI is now a page inside the main window, so messages go to the main window.
        private const string MainWindowTitle = "App Group";
        private readonly int groupId;
        private readonly string groupIdFilePath;
        private readonly string logFilePath;



        // windowTitle is ignored; kept so existing callers still compile.
        public EditGroupHelper(string windowTitle, int groupId) {
            this.groupId = groupId;

        }

        public bool IsExist() {
            IntPtr hWnd = NativeMethods.FindWindow(null, MainWindowTitle);
            return hWnd != IntPtr.Zero;
        }

        public void Activate() {
            IntPtr hWnd = NativeMethods.FindWindow(null, MainWindowTitle);
            if (hWnd != IntPtr.Zero) {
                NativeMethods.SendString(hWnd, $"__SHOW_EDIT__|{groupId}");
            }
        }
    }
}