using Microsoft.UI.Xaml;
using System;

namespace FolderPopup
{
    internal static class FolderSettings
    {
        public static bool WindowAnimation { get; set; } = true;
        public static bool ContentAnimation { get; set; } = true;
        public static bool HoverToOpen { get; set; } = true;
        public static bool ShowIndicator { get; set; } = true;
        public static int HoverDelay { get; set; } = 400;

        // The popup theme as the host last reported it (Configure), for the Folder tab preview.
        public static ElementTheme Theme { get; set; } = ElementTheme.Default;

        // Customization used by the next popup that is shown: own settings, or the main popup's (see FolderPopupExtension).
        public static Look Current { get; set; } = Look.Default;

        // The main group the current popup chain was opened from. Null (older host, Home): no edit button in the header.
        public static string RootGroup { get; set; }
    }
}