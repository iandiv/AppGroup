namespace AppGroup {
    // One place for every size that depends on the group's "Icon size" setting.
    // Used by PopupWindow (real popup) and EditGroupPage.CustomizePreview (preview).
    internal readonly record struct IconMetrics(
        int Icon,          // icon image size
        int Button,        // plain item button (no label)
        int ButtonLabel,   // item button with label below
        int HeightH,       // item height with label on the right
        int WidthH) {      // item width with label on the right

        public static IconMetrics For(string name) => name switch {
            "Tiny" => new IconMetrics(16, 28, 44, 28, 160),
            "Small" => new IconMetrics(20, 34, 50, 34, 170),
            "Large" => new IconMetrics(32, 50, 68, 50, 200),
            _ => new IconMetrics(24, 40, 56, 40, 180)     // Normal = the current look
        };
    }
}