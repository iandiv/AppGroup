namespace FolderPopup
{
    // The host sends {"main": {...}} with every folder request: the appearance of the main popup.
    // Every field is optional: one the host leaves out keeps this extension's own value (see Look.FromMain).
    // Property names are matched without regard to case.
    internal sealed class MainPayload
    {
        public MainDto Main { get; set; }
        public string Root { get; set; }   // the main group the popup chain was opened from (null on an older host or Home)
    }

    internal sealed class MainDto
    {
        public string IconSize { get; set; }        // Tiny | Small | Normal | Large
        public bool? ShowLabels { get; set; }
        public int? LabelSize { get; set; }
        public string LabelPosition { get; set; }   // Right | Bottom (Left and Top are drawn as Right and Bottom)
        public int? Columns { get; set; }
        public bool? ShowHeader { get; set; }
        public string HeaderPosition { get; set; }  // Top | Bottom
        public string Layout { get; set; }          // Default | Card
        public bool? ShowTooltips { get; set; }
        public bool? ShowEditButton { get; set; }
        public bool? ShowSearchButton { get; set; }
        public string SearchPosition { get; set; }  // Top | Bottom, else the header's side
    }
}