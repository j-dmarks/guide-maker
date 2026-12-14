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

Copy everything in `publish` (the exe and its five DLLs) to where people will run it. The exe is compressed
(about 58 MB), which matters when it is run from a network share: an uncompressed exe took about 18 seconds to
open from one, the compressed exe about 1.5 seconds. Running it from a local folder is quicker still.

## Using it

| Action | How |
|---|---|
| Record | **Record** minimizes the app and shows a floating bar (Pause / Stop). Clicks on the bar are ignored. |
| Capture area | *Capture window* (the clicked window, including open menus) or *Capture full screen* (whole monitor). |
| Web page only | With *Capture window*, screenshots of Chrome, Edge, Brave, Vivaldi, Opera or Firefox are cropped to the web page (no tabs, address bar or bookmarks bar). Clicks on the browser's own toolbar still show the whole window. |
| Edit | Click a description to edit it. Text in "quotes" is bolded in exports. Reorder or delete with the buttons on each card. |
| Sections and text | The **+** button on a card inserts a **section heading** or **text** below (or above) it, or a numbered step without a screenshot. Step numbers start again at 1 after each heading. Text has no number and can have several lines (press Enter). **Add at the end** (under the list) adds a heading or text after the last step: add a heading, then Record, to record the next part of a task into the same guide. |
| Combine guides | **Add at the end → Saved guide as a section...** adds saved guides to the one that's open, each under a heading made from its title. Select several at once; they're put in number order ("1. ...", "2. ...") whatever order you pick them in. Steps already in the guide get a heading of their own first. |
| Crop | Click the crop button on a step (or double-click its screenshot). Drag to choose the area to keep, drag inside the box to move it, drag the handles to resize. **Focus on click** (F) zooms to the highlighted control. Cropping keeps the original, so you can change it or **Restore original** later, even after saving and reopening. Copy, PDF and HTML use the cropped image. |
| Copy all | **Copy all** (or Ctrl+Shift+C, or Ctrl+C when not editing text) puts the whole guide on the clipboard as HTML + RTF + text. Paste into desktop Outlook, Word or OneNote. |
| Web email | **Copy for web email** embeds images inside the HTML, for Gmail, Outlook on the web and the new Outlook. |
| PDF / HTML | **Export** → **PDF document...** (Letter, page numbers) or **Web page (HTML)...** (one self-contained file). |
| Save | **Save...** writes a `.guide` file (a zip with the steps and screenshots) to edit later. |
| Settings | The gear button (or Ctrl+,). **Guide folder**: where Open and Save start. **Export folder**: where PDFs and web pages go (empty: next to the guide). **Open the last guide** at startup. **Open .guide files by double-clicking**: sets up the file type for your Windows account (no admin needed) and gives the files the app's icon. **Screenshots** / **Web page only** defaults (the toolbar choices are remembered too). **Minimize while recording**. **Click highlight** colour, or none. **PDF page size** (Letter or A4) and a **PDF footer** line such as your company name and support number. **After exporting**: ask, open the file, show it in File Explorer, or do nothing. Settings are kept per Windows user in `%APPDATA%\GuideMaker\settings.json`, so everyone running the shared exe has their own. |

## How it works

- `Capture/MouseHook.cs` – system-wide low-level mouse hook (`WH_MOUSE_LL`).
- `Capture/Recorder.cs` – screenshots on mouse-down, detects double-clicks, draws the orange highlight.
- `Capture/ElementDescriber.cs` – Windows UI Automation finds the control that was clicked (button, menu item, field, tab, link...) and writes the sentence.
  The lookup starts at mouse-down and the click is held for up to 180 ms, so menus, drop-down lists and fields are described as they were *before* the click changed them.
  Web pages get extra handling: Chromium's accessibility is switched on when recording starts, images/labels that the browser reports as "the whole page" are resolved by searching down the page's tree, clicking a checkbox's label is described as the checkbox, and options picked from an open `<select>` list are described as *Select "X" from the "Y" drop-down*.
  In Chrome/Edge the app keeps asking what's under the mouse while it hovers, and re-checks at click time, because Chromium's first answer is a bounding-box guess that's wrong for drop-down menus and pop-overs. Icon-font characters are removed from names, and list items / table cells / panels that are "named" after all their text are described by the text actually under the mouse.
- **Troubleshooting a description:** every recording writes `%TEMP%\GuideMaker\describe.log` (overwritten on the next recording), showing for each step what UI Automation returned and how the sentence was chosen. It contains on-screen text, so check it before sharing.
- `Export/` – clipboard (CF_HTML + RTF with embedded PNGs), PDF (MigraDoc), HTML.
- `Settings/AppSettings.cs` – the settings file; `Settings/FileAssociation.cs` – the .guide file type (HKEY_CURRENT_USER\Software\Classes); `SettingsWindow.xaml` – the settings page.
- `Themes/Theme.xaml` – the app's colours, fonts and control styles (buttons, switch, drop-down, menus, tooltips, scroll bars).
  `Ui/TitleBar.cs` colours the Windows 11 title bar to match (white for the main window, dark for the crop window).

## Notes

- PDFsharp-MigraDoc is pinned to **6.2.4**, the last MIT-licensed version. 6.5+ is AGPL / commercial, so don't upgrade without checking the license.
- Clicks in apps running as administrator can't be described (or sometimes captured) unless Guide Maker also runs as administrator.
- Keystrokes aren't recorded, so typed text (including passwords) never lands in a guide. Add "Type ..." steps by hand with the **+** button.
- Screenshots show whatever is on screen. Check them for customer data before sending a guide.
