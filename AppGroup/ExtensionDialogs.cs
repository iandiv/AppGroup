using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace AppGroup;

internal static class ExtensionDialogs {
    public static async Task<bool> ConfirmInstallAsync(XamlRoot xamlRoot, string agxPath,
        Func<ExtPackageInfo, IProgress<(int Percent, string Text)>, Task<CustomDialog.DialogOutcome>> install) {
        var pkg = ExtensionManager.ReadPackage(agxPath);
        if (pkg == null) {   // invalid package: nothing is installed
            await CustomDialog.ShowAsync(xamlRoot, Loc.T("ExtInstallFailed"),
                CustomDialog.Hero("\uE783", "critical", Loc.T("ExtNotValidPackage")),
                null, "OK", card: false);
            return false;
        }

        try {
            string? current = ExtensionManager.InstalledVersion(pkg.Id);
            bool update = current != null;
            string newVer = string.IsNullOrEmpty(pkg.Version) ? Loc.T("ExtUnknownVersion") : pkg.Version;
            string curVer = update && !string.IsNullOrEmpty(current) ? current! : Loc.T("ExtUnknownVersion");
            bool downgrade = ExtensionUpdateChecker.IsOlder(pkg.Version, current);

            string sub = !string.IsNullOrEmpty(pkg.Description) ? pkg.Description
                : update ? Loc.T("ExtSubUpdate") : Loc.T("ExtSubInstall");

            var body = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 12, 0) };   // right margin keeps text clear of the scrollbar
            body.Children.Add(CustomDialog.Hero(update ? "\uE895" : "\uE896", "accent", pkg.Name, sub,
       update ? curVer : null, newVer, pkg.IconPath, pkg.IconGlyph));

            // Author and website are declared by the package. AppGroup does not verify them.
            // The author's name is the link to the website; without an author the website shows on its own.
            bool hasSite = TryWebsite(pkg.Website, out var site);
            bool hasAuthor = !string.IsNullOrWhiteSpace(pkg.Author);
            if (hasAuthor) {
                var by = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                by.Children.Add(new TextBlock { Text = Loc.T("ExtAuthorLabel"), FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
                if (hasSite)
                    by.Children.Add(new HyperlinkButton {
                        Content = pkg.Author,
                        NavigateUri = site,
                        FontSize = 12,
                        Padding = new Thickness(4, 0, 0, 0)
                    });
                else
                    by.Children.Add(new TextBlock { Text = pkg.Author, FontSize = 12, Opacity = 0.7, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                body.Children.Add(by);
            }
            else if (hasSite)
                body.Children.Add(new HyperlinkButton {
                    Content = site.Host,
                    NavigateUri = site,
                    FontSize = 12,
                    Padding = new Thickness(0),
                    HorizontalAlignment = HorizontalAlignment.Center
                });

            // Where this extension's updates come from. The package declares it and decides it for every later update,
            // so the user sees it before trusting. Changing it between versions is called out.
            var source = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            source.Children.Add(new TextBlock { Text = Loc.T("ExtUpdatesComeFrom"), FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
            source.Children.Add(new HyperlinkButton {
                Content = "github.com/" + pkg.Repo,
                NavigateUri = new Uri("https://github.com/" + pkg.Repo),
                FontSize = 12,
                Padding = new Thickness(4, 0, 0, 0)
            });
            body.Children.Add(source);
            string? oldRepo = update ? ExtensionManager.Get(pkg.Id)?.Repo : null;
            if (oldRepo != null && !oldRepo.Equals(pkg.Repo, StringComparison.OrdinalIgnoreCase))
                body.Children.Add(new TextBlock {
                    Text = Loc.T("ExtRepoMoves", oldRepo, pkg.Repo),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCautionBrush"]
                });

            // What the extension asks the host to wire up, read from its manifest. An update marks what the installed version did not have.
            if (pkg.Capabilities is { Length: > 0 } caps) {
                body.Children.Add(new TextBlock { Text = Loc.T("ExtThisExtension"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                var known = update ? ExtensionManager.Get(pkg.Id)?.Capabilities ?? Array.Empty<string>() : Array.Empty<string>();
                foreach (var c in caps) {
                    bool isNew = update && !known.Contains(c);
                    var line = new TextBlock { Text = "\u2022  " + c + (isNew ? "  " + Loc.T("ExtNewInVersion") : ""), FontSize = 12, TextWrapping = TextWrapping.Wrap };
                    if (isNew) line.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCautionBrush"];
                    body.Children.Add(line);
                }
            }

            // Shows only the changelog entry of the version being installed; nothing if it has none.
            var changes = ExtensionManager.ChangesFor(pkg.Changelog ?? Array.Empty<ChangelogEntry>(), pkg.Version);
            if (changes.Count > 0) {
                body.Children.Add(new TextBlock { Text = Loc.T("ExtWhatsNew"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                // One entry is just "the version being installed", so its heading is left out. Several entries need their headings.
                body.Children.Add(BuildChangelog(changes, showVersions: changes.Count > 1));
            }

            // The whole body scrolls, so a long "What's new" can never push the buttons off the screen.
            var scroll = new ScrollViewer {
                Content = body,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = Math.Max(200, Math.Min(420, xamlRoot.Size.Height - 280))
            };

            return await CustomDialog.ShowAsync(xamlRoot, downgrade ? Loc.T("ExtDlgDowngradeTitle") : update ? Loc.T("ExtDlgUpdateTitle") : Loc.T("ExtDlgInstallTitle"),
                scroll, Loc.T("DialogCancel"), downgrade ? Loc.T("ExtDowngrade") : update ? Loc.T("ExtUpdate") : Loc.T("ExtInstall"), card: false, onConfirm: p => install(pkg, p),
                consentText: Loc.T("ExtConsent"));
        }
        finally {
            try { if (pkg.IconPath != null) File.Delete(pkg.IconPath); } catch { }
        }
    }

    public static Task<bool> ConfirmUninstallAsync(XamlRoot xamlRoot, ExtensionEntry e,
        Func<IProgress<(int Percent, string Text)>, Task<CustomDialog.DialogOutcome>> uninstall) {
        var content = CustomDialog.Hero("\uE74D", "critical", Loc.T("ExtRemoveQuestion", e.Name),
Loc.T("ExtRemoveBody"), imagePath: e.IconPath, iconGlyph: e.IconGlyph);
        return CustomDialog.ShowAsync(xamlRoot, Loc.T("ExtUninstallTitle"), content, Loc.T("DialogCancel"), Loc.T("ExtUninstall"),
            card: false, onConfirm: uninstall);
    }

    /// <summary>Only http(s) websites become links; anything else in the manifest is ignored.</summary>
    internal static bool TryWebsite(string? text, out Uri uri) {
        if (Uri.TryCreate(text, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)) {
            uri = u; return true;
        }
        uri = null!; return false;
    }

    /// <summary>The changelog as a list: a "v1.0.5 · date" heading per release, one line per change. Used by the install dialog and the settings page.</summary>
    internal static UIElement BuildChangelog(IReadOnlyList<ChangelogEntry> entries, bool showVersions = true) {
        var root = new StackPanel { Spacing = 10 };
        foreach (var entry in entries) {
            var item = new StackPanel { Spacing = 2 };
            string head = $"v{entry.Version.TrimStart('v', 'V')}" + (string.IsNullOrWhiteSpace(entry.Date) ? "" : $" · {entry.Date}");
            if (showVersions)
                item.Children.Add(new TextBlock { Text = head, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Opacity = 0.8 });
            foreach (var change in entry.Changes)
                item.Children.Add(new TextBlock { Text = "•  " + change, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
            root.Children.Add(item);
        }
        return root;
    }
}