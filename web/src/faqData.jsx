const GH_ASSET = 'https://github.com/user-attachments/assets/ed518124-53a7-40c4-97cb-42d7ac331d63'
const link = { color: 'var(--accent)', textDecoration: 'underline', textUnderlineOffset: 2 }

export const FAQ = [
  {
    category: 'General Usage',
    items: [
      {
        q: 'Is AppGroup safe to use?',
        a: <p>AppGroup is open source under the MIT license, so its code is public on GitHub. App updates are checked with SHA-256 when GitHub provides a digest. As with any download, get it from the official Releases page.</p>,
      },
      {
        q: 'How do I install and start using it?',
        a: <p>Download the latest version from the Releases page and open it. Create your first group in the main window, add a few apps, then drag the group icon onto your taskbar to pin it.</p>,
      },
      {
        q: 'Should I use the installed or the portable version?',
        a: <p>Either works. The portable version keeps your groups in its own folder instead of AppData, so it is the one to choose if you want everything in one place.</p>,
      },
      {
        q: 'What is AppGroup?',
        a: <p>AppGroup is a free, open-source Windows taskbar organizer and app launcher. You put apps into named groups, pin a group's shortcut to the taskbar, and open it to launch the apps inside.</p>,
      },
      {
        q: 'Does AppGroup replace or modify the Windows taskbar?',
        a: <p>No. AppGroup creates a shortcut for each group. When you pin it, Windows keeps managing the taskbar; AppGroup provides the popup and the group's contents.</p>,
      },
      {
        q: 'Which Windows versions does AppGroup support?',
        a: <p>Windows 10 version 1809 (build 17763) or later, including Windows 11. Check the release notes for requirements specific to a release.</p>,
      },
      {
        q: 'How do I add UWP apps (like Calculator or Settings)?',
        a: (
          <>
            <p>Drag them into a group from either of these:</p>
            <ul>
              <li><span>The <strong>Windows Start Menu</strong>.</span></li>
              <li>
                <span>
                  <strong>shell:AppsFolder</strong>: press <strong>Win + R</strong>, type <code>shell:AppsFolder</code>, and press <strong>Enter</strong> to see all installed Win32 and UWP apps.
                </span>
              </li>
            </ul>
          </>
        ),
      },
      {
        q: 'How do I pin a group to the Windows Taskbar?',
        a: (
          <ul>
            <li><span><strong>Method A:</strong> Drag the group icon onto your taskbar.</span></li>
            <li>
              <span>
                <strong>Method B:</strong> Click the three-dot (⋮) menu on the group, select <strong>Open File Location</strong>, then right-click the shortcut and select <strong>Pin to Taskbar</strong>.
              </span>
            </li>
          </ul>
        ),
      },
      {
        q: 'Can I nest groups within other groups?',
        a: <p>Yes. Add an existing group as an item inside another group. The nested group opens as its own popup.</p>,
      },
      {
        q: 'Can I use custom icons for my groups?',
        a: (
          <p>
            Yes. You can use standard icon files or point to an <strong>.exe</strong> file to extract its icon. There is also a <strong>Grid icon</strong> style that automatically generates a preview from the apps within the group.
          </p>
        ),
      },
    ],
  },
  {
    category: 'Compatibility & Features',
    items: [
      {
        q: 'Does AppGroup support Brave or other browsers for PWA apps?',
        a: <p>Yes, it supports <strong>Brave</strong> and other Chromium-based browsers for Progressive Web Apps (PWA).</p>,
      },
      {
        q: 'Can I migrate from TaskbarGroups?',
        a: (
          <>
            <ol>
              <li><span>Click ⋮ in the main window → <strong>Import</strong> → choose <strong>TaskbarGroups</strong>.</span></li>
              <li>
                <span>
                  In the dialog, select the folder that contains <code>config</code>, then click <strong>Select Folder</strong>.
                  <ul>
                    <li>
                      <span>
                        <strong>TaskbarGroupsFluent:</strong> type <code>%APPDATA%\Jack Schierbeck</code> into the address bar and press <strong>Enter</strong>. Then click the <strong>taskbar-groups</strong> folder.
                      </span>
                    </li>
                    <li><span><strong>TaskbarGroups:</strong> locate your TaskbarGroups folder.</span></li>
                  </ul>
                </span>
              </li>
              <li><span>A preview shows all groups. Pick the ones you want to include and confirm. They're added to your existing groups.</span></li>
            </ol>
            <p style={{ marginTop: 10 }}>
              <strong>Note:</strong> The import automatically finds the <code>config</code> folder. Don't select the <code>config</code> folder itself, since that isn't supported yet. Select its parent folder.
            </p>
            <video
              src={GH_ASSET}
              autoPlay
              loop
              muted
              playsInline
              aria-label="Demo of importing groups from TaskbarGroups with a preview"
              style={{ width: '100%', borderRadius: 8, marginTop: 10, border: '1px solid rgba(255,255,255,0.06)' }}
            />
          </>
        ),
      },
      {
        q: 'My groups are missing in the portable version. Why?',
        a: (
          <p>
            Since v1.6.0, the portable version stores groups in its own directory instead of <code>AppData\Local\AppGroup\Groups</code>. Export your groups as an <strong>.agz</strong> file from the installed version and import them into the portable one.
          </p>
        ),
      },
      {
        q: 'What are AGX extensions?',
        a: <p>Optional features that run on top of AppGroup, such as Folder Popup, Nested Groups, Show on Tray, and Group Hotkeys. Manage them on the <strong>Extensions</strong> page: disable, uninstall, update, or install from a file. Installing or updating one requires a trust confirmation.</p>,
      },
      {
        q: 'What happens if an extension crashes?',
        a: <p>AppGroup can disable an extension that keeps failing. After an unexpected exit it tries to find the cause; if it can't, it starts in <strong>Safe mode</strong> without loading extensions.</p>,
      },
      {
        q: 'Does it support different taskbar positions?',
        a: <p>Yes. AppGroup supports taskbars positioned at the <strong>top, bottom, left, or right</strong>.</p>,
      },
      {
        q: 'Can I run apps as Administrator?',
        a: <p>Yes, there is an option to configure specific apps within a group to <strong>Run as Administrator</strong>.</p>,
      },
    ],
  },
  {
    category: 'Security & Troubleshooting',
    items: [
      {
        q: 'Is AppGroup safe? Why might my antivirus flag it?',
        a: (
          <p>
            The source code is public. Each release's notes link to VirusTotal reports for its files. Those are snapshots for those exact files, not proof of safety. If your antivirus flags a file, confirm you downloaded it from the official Releases page, compare it with the VirusTotal reports in that release's notes, and report it in{' '}
            <a href="https://github.com/iandiv/AppGroup/issues" target="_blank" rel="noopener noreferrer" style={link}>GitHub Issues</a>.
          </p>
        ),
      },
      {
        q: 'What should I do if a shortcut breaks?',
        a: <p>If a shortcut's target is moved or deleted, re-add it using the correct path.</p>,
      },
      {
        q: 'Does AppGroup have an auto-update feature?',
        a: <p>Yes. On <strong>About</strong>, use <strong>Check for updates</strong> and <strong>Download</strong>. AppGroup picks the matching Setup or Portable package and checks its SHA-256 digest when GitHub provides one. Extensions update separately, from <strong>Extensions &gt; Installed</strong>.</p>,
      },
    ],
  },
  {
    category: 'Support & Development',
    items: [
      {
        q: 'How can I support the project?',
        a: (
          <p>
            The developer accepts donations via{' '}
            <a href="https://ko-fi.com/iandiv" target="_blank" rel="noopener noreferrer" style={link}>Ko-fi</a>.
          </p>
        ),
      },
      {
        q: 'What license is AppGroup released under?',
        a: <p>AppGroup is released under the <strong>MIT License</strong>: free to use, with public source code.</p>,
      },
    ],
  },
]
