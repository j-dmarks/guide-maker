# Guide Maker

A Windows step recorder (like Scribe / Windows Steps Recorder) for writing how-to guides for customers.
Press **Record**, do the task in any application, press **Stop**. Every click becomes a step with an
annotated screenshot and an automatic description such as *Click the "Save" button in Microsoft Word.*

## Build & run

Requires the .NET 9 SDK on Windows 10/11.

```powershell
dotnet run --project src\GuideMaker
```

To make a standalone exe to give to colleagues (nothing else needs installing on their PCs):

```powershell
dotnet publish src\GuideMaker -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

This makes one file, `publish\GuideMaker.exe` (about 62 MB). Copy it to where people will run it: nothing else
is needed. The first time each version runs, it unpacks everything inside it (about 120 MB: the app, .NET and
WPF) to `%TEMP%\.net\GuideMaker`, which takes a few seconds, and from then on it runs from there. Each new version
deletes the folders older versions unpacked. The exe is compressed, which matters when it is run from a network
share: an uncompressed exe took about 18 seconds to open from one, the compressed exe about 1.5 seconds. Running
it from a local folder is quicker still (under a second once unpacked).

## Releasing a new version

The version number is `<Version>` in `src\GuideMaker\GuideMaker.csproj` (major.minor.patch, e.g. 1.0.1 for a fix,
1.1.0 for new features). Copies of Guide Maker check GitHub for the latest release once a day and offer to update
themselves, so releasing is how an update reaches people:

1. Change `<Version>`, and add a `## 1.0.1` section at the top of [CHANGELOG.md](CHANGELOG.md). That text becomes
   the release notes, which people see under "What's new" when they're offered the update.
2. Commit and push.
3. Tag the commit and push the tag:

   ```powershell
   git tag v1.0.1
   git push origin v1.0.1
   ```

GitHub Actions ([.github/workflows/release.yml](.github/workflows/release.yml)) then builds `GuideMaker.exe` and
publishes it as the release, in about 3 minutes (see the repository's **Actions** tab). It stops without releasing if
the tag doesn't match `<Version>`.

The update check reads `https://api.github.com/repos/j-dmarks/guide-maker/releases/latest` without signing in, so
the repository must be public. Updating downloads the release's `GuideMaker.exe` next to the running exe, checks it
(size, GitHub's SHA-256, and that the file says it's Guide Maker at that version), renames the running exe to
`GuideMaker.exe.1.old` and puts the new one in its place. Windows allows renaming a running exe, so this works while
other people have it open from a shared folder. The `.old` file is deleted at a later start, once nobody is using it.

This only works because the exe runs from its unpacked copy in `%TEMP%\.net\GuideMaker` and never reads itself
again after starting (`IncludeAllContentForSelfExtract` in the csproj). Without that, .NET reads the app's code
from the exe as it's needed, so anyone with it open, including the copy doing the update, crashes the next time
they need more code once the exe has been renamed. Versions 1.0.0 and 1.1.0 were built that way: updating from
them installs the new version and then closes the app.

## Using it

| Action | How |
|---|---|
| Record | **Record** minimizes the app and shows a floating bar (Pause / Stop). Clicks on the bar are ignored. **Ctrl+Shift+F10** stops recording from any app (a global hotkey, registered only while recording), and closing the bar (Alt+F4, or from the taskbar) stops it too. |
| Record into the middle | The **+** button on a card → **Record new steps below** / **above**: the recorder inserts each new step after the previous one, starting there, instead of appending. If the step it last added is deleted while recording, it carries on at the end. The Record button still appends. |
| Paste screenshots | **Ctrl+V** (when not typing, or when the clipboard holds only a picture) pastes a copied screenshot (`Windows+Shift+S`, Print Screen, "Copy image", picture files copied in File Explorer) as a new step after the selected item, or into the selected step if it has no screenshot. Also **Add → Screenshot**, the **+** menu, and dragging picture files onto a card. Right-click a screenshot to replace (copied screenshot or file), copy or remove it. Text and tips can have a screenshot too. Pictures are saved as PNG at 96 dpi; clipboard bitmaps' alpha is ignored. |
| Picture position | The picture position button on a card (or the screenshot's right-click menu): **below** the text, or on the **left** or **right** with the text beside it. Saved as `Side` (`Below`, `Left`, `Right`; left out when never chosen). On the card the picture moves into a column beside the text (at most 320 px wide). Emails and web pages use a two-cell table (picture at most 300 px), RTF a table row, PDFs a table row (picture at most 3 in; tips get a third column). PDF text over 1,500 characters stays above its picture, since a row can't break across pages. A handbook still puts small step screenshots beside the text when no position was chosen; choosing **below** stops that. |
| Capture area | *Capture window* (the clicked window, including open menus) or *Capture full screen* (whole monitor). |
| Web page only | With *Capture window*, screenshots of Chrome, Edge, Brave, Vivaldi, Opera or Firefox are cropped to the web page (no tabs, address bar or bookmarks bar). Clicks on the browser's own toolbar still show the whole window. |
| Edit | Click a description to edit it. Text in "quotes" is bolded in exports. Reorder or delete with the buttons on each card. |
| Format | Steps, text and tips can have **bold** (Ctrl+B), *italic* (Ctrl+I), underline (Ctrl+U), bulleted (Ctrl+Shift+L) and numbered (Ctrl+Shift+N) lists; Tab / Shift+Tab indent a list item. The buttons appear under the text while you edit it. Pasting keeps only the text. The formatting shows in Copy all, HTML and both PDFs. |
| Sections and text | The **+** button on a card inserts a **section** or **sub-section heading**, **text** or a **tip** below (or above) it, or a numbered step without a screenshot. Step numbers start again at 1 after each heading. Text has no number and can have several lines (press Enter). A tip is text in a shaded box with a lightbulb (the lightbulb button on a text card switches it); a sub-section is a smaller heading, indented under its section in a handbook's contents (the button next to the arrows on a heading switches it). The **Add** bar under the list adds any of these after the last step: add a heading, then Record, to record the next part of a task into the same guide. |
| Combine guides | **Add at the end → Saved guide as a section...** adds saved guides to the one that's open, each under a heading made from its title. Select several at once; they're put in number order ("1. ...", "2. ...") whatever order you pick them in. Steps already in the guide get a heading of their own first. |
| Crop | Click the crop button on a step (or double-click its screenshot). Drag to choose the area to keep, drag inside the box to move it, drag the handles to resize. **Focus on click** (F) zooms to the highlighted control. Cropping keeps the original, so you can change it or **Restore original** later, even after saving and reopening. Copy, PDF and HTML use the cropped image. |
| Copy all | **Copy all** (or Ctrl+Shift+C, or Ctrl+C when not editing text) puts the whole guide on the clipboard as HTML + RTF + text. Paste into desktop Outlook, Word or OneNote. |
| Web email | **Copy for web email** embeds images inside the HTML, for Gmail, Outlook on the web and the new Outlook. |
| PDF / HTML | **Export** → **PDF handbook...**, **PDF step by step...** or **Web page (HTML)...** (one self-contained file). The handbook has a coloured title band on every page, a contents page with dotted lines to page numbers (and PDF bookmarks) when there are two or more headings, compact numbered steps with screenshots up to about 3.4 in wide beside their text, and tips in shaded boxes. Step by step is the original layout: each step and then its screenshot. Both are Letter or A4 with page numbers. |
| Save | **Save...** writes a `.guide` file (a zip with the steps and screenshots) to edit later. |
| Settings | The gear button (or Ctrl+,). **Light or dark mode**: follow Windows (the default, and it changes when Windows does), or always light or dark. Copied and exported guides always have a white background. **Guide folder**: where Open and Save start. **Export folder**: where PDFs and web pages go (empty: next to the guide). **Open the last guide** at startup. **Open .guide files by double-clicking**: sets up the file type for your Windows account (no admin needed) and gives the files the app's icon. **Screenshots** / **Web page only** defaults (the toolbar choices are remembered too). **Minimize while recording**. **Click highlight** colour, or none. **PDF page size** (Letter or A4) and a **PDF footer** line such as your company name and support number. **Handbook colour** (presets or your own hex code) and **Handbook logo** (copied as `logo.png` next to the settings file, shown on the contents page). **After exporting**: ask, open the file, show it in File Explorer, or do nothing. Settings are kept per Windows user in `%APPDATA%\GuideMaker\settings.json`, so everyone running the shared exe has their own. |
| Help | The **?** button: **How to use Guide Maker** (F1), **Keyboard shortcuts**, **Check for updates...**, **Release notes** (GitHub) and **About** (the version). |
| Updates | Once a day at startup (Settings → **Check for updates when Guide Maker starts**, on by default), a bar says when a newer version is on GitHub. **Update...** shows what's new; **Update now** downloads and installs it; **Restart now** starts it. Nothing is installed without asking. If you can't change files in the exe's folder, it offers the download page instead. |

## How it works

- `Capture/MouseHook.cs` – system-wide low-level mouse hook (`WH_MOUSE_LL`).
- `Capture/Recorder.cs` – screenshots on mouse-down, draws the orange highlight. Presses of the same button on the same spot within the double-click time (by Windows' event times) go into the step before: a double-click, a triple-click, or presses that repeat on their own. A press of a button the hook hasn't seen released is ignored. The log marks presses sent by software. Steps go at the end, or after the previous new step when recording into the middle.
- `Capture/PastedScreenshots.cs` – reads pasted or dropped pictures (clipboard PNG, bitmap or DIB, or picture files) and saves them as PNGs in the guide's work folder.
- `Capture/ElementDescriber.cs` – Windows UI Automation finds the control that was clicked (button, menu item, field, tab, link...) and writes the sentence.
  The lookup starts at mouse-down and the click is held for up to 180 ms, so menus, drop-down lists and fields are described as they were *before* the click changed them.
  Web pages get extra handling: Chromium's accessibility is switched on when recording starts, images/labels that the browser reports as "the whole page" are resolved by searching down the page's tree, clicking a checkbox's label is described as the checkbox, and options picked from an open `<select>` list are described as *Select "X" from the "Y" drop-down*.
  In Chrome/Edge the app keeps asking what's under the mouse while it hovers, and re-checks at click time, because Chromium's first answer is a bounding-box guess that's wrong for drop-down menus and pop-overs. Icon-font characters are removed from names, and list items / table cells / panels that are "named" after all their text are described by the text actually under the mouse.
- **Troubleshooting a description:** every recording writes `%TEMP%\GuideMaker\describe.log` (overwritten on the next recording), showing for each step what UI Automation returned and how the sentence was chosen. It contains on-screen text, so check it before sharing.
- `Models/WorkFolders.cs` – each open guide keeps its screenshots in `%TEMP%\GuideMaker\<guid>`, with an `in-use` file held open (no sharing, deleted on close, crashes included) so other copies of the app leave it alone. Closing or replacing a guide deletes an empty folder; one with screenshots stays for 2 days, because Copy all's HTML links to those files and a guide can be pasted after it's closed. Each start, in the background, deletes guide folders that aren't in use and haven't changed for 2 days (folders from older versions have no `in-use` file, so only the age counts for them).
- `Models/RichText.cs` – formatted text: paragraphs and nested bulleted/numbered list items made of bold/italic/underline spans. In a .guide file it's
  saved as `Rich` (a small Markdown-like markup: `**bold**`, `*italic*`, `__underline__`, `- ` / `1. ` list lines indented two spaces per level,
  backslash escapes) next to the plain `Description`, which older versions read. The formatting is only used while its plain text still matches
  the description, so a description changed elsewhere (by an older version, or by a recording) just loses its formatting. Headings save `Level`
  (2 = sub-section) and text saves `Tip`. `Ui/RichEdit.cs` is the RichTextBox editor in the cards; it converts between the two.
- `Export/` – clipboard (CF_HTML + RTF with embedded PNGs), PDF step by step (`PdfExporter`) and PDF handbook (`HandbookExporter`), both
  MigraDoc with shared text and tip-box layout in `PdfText.cs`, and HTML. The tips' lightbulb is the Segoe MDL2 Assets icon font, embedded in the PDF.
- `Settings/AppSettings.cs` – the settings file; `Settings/FileAssociation.cs` – the .guide file type (HKEY_CURRENT_USER\Software\Classes); `SettingsWindow.xaml` – the settings page.
- `Updates/UpdateService.cs` – the version, asking GitHub for the latest release, downloading, checking and swapping the exe; `UpdateWindow.xaml` – what's new, progress, restart.
- `HelpWindow.xaml` – the help, written in `Help/Help.md` (a small subset of Markdown, built into the exe). Edit that file to change the help.
- `Themes/Theme.xaml` – the app's light colours, fonts and control styles (buttons, switch, drop-down, menus, tooltips, scroll bars, progress bar).
  `Themes/Dark.xaml` has the same colour keys with dark values; `Ui/Theme.cs` adds it on top for dark mode (and removes it for light), following the
  setting or Windows' "app mode" (`AppsUseLightTheme`), which it re-reads whenever Windows says its settings changed. Refer to palette colours with
  `DynamicResource` (or `SetResourceReference` in code) so they switch while windows are open; a `StaticResource` colour stays light.
  `Ui/TitleBar.cs` colours the Windows 11 title bar to match, and again on each switch (the crop window and recording bar are always dark).

## Notes

- PDFsharp-MigraDoc is pinned to **6.2.4**, the last MIT-licensed version. 6.5+ is AGPL / commercial, so don't upgrade without checking the license.
- Clicks in apps running as administrator can't be described (or sometimes captured) unless Guide Maker also runs as administrator.
- Keystrokes aren't recorded, so typed text (including passwords) never lands in a guide. Add "Type ..." steps by hand with the **+** button.
- Screenshots show whatever is on screen. Check them for customer data before sending a guide.
