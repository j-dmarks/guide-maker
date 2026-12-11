# Guide Recorder

A Windows step recorder (like Scribe / Windows Steps Recorder) for writing how-to guides for customers.
Press **Record**, do the task in any application, press **Stop**. Every click becomes a step with an
annotated screenshot and an automatic description such as *Click the "Save" button in Microsoft Word.*

## Build & run

Requires the .NET 9 SDK on Windows 10/11.

```powershell
dotnet run --project src\GuideRecorder
```

To make a standalone exe to give to colleagues:

```powershell
dotnet publish src\GuideRecorder -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

## Using it

| Action | How |
|---|---|
| Record | **Record** minimizes the app and shows a floating bar (Pause / Stop). Clicks on the bar are ignored. |
| Capture area | *Capture window* (the clicked window, including open menus) or *Capture full screen* (whole monitor). |
| Web page only | With *Capture window*, screenshots of Chrome, Edge, Brave, Vivaldi, Opera or Firefox are cropped to the web page (no tabs, address bar or bookmarks bar). Clicks on the browser's own toolbar still show the whole window. |
| Edit | Click a description to edit it. Text in "quotes" is bolded in exports. Reorder, delete or insert text-only note steps with the buttons on each card. |
| Crop | Click the crop button on a step (or double-click its screenshot). Drag to choose the area to keep, drag inside the box to move it, drag the handles to resize. **Focus on click** (F) zooms to the highlighted control. Cropping keeps the original, so you can change it or **Restore original** later, even after saving and reopening. Copy, PDF and HTML use the cropped image. |
| Copy all | **Copy all** (or Ctrl+Shift+C, or Ctrl+C when not editing text) puts the whole guide on the clipboard as HTML + RTF + text. Paste into desktop Outlook, Word or OneNote. |
| Web email | **Copy for web email** embeds images inside the HTML, for Gmail, Outlook on the web and the new Outlook. |
| PDF / HTML | **Export PDF...** (Letter, page numbers) and **Export HTML...** (one self-contained file). |
| Save | **Save...** writes a `.guide` file (a zip with the steps and screenshots) to edit later. |

## How it works

- `Capture/MouseHook.cs` – system-wide low-level mouse hook (`WH_MOUSE_LL`).
- `Capture/Recorder.cs` – screenshots on mouse-down, detects double-clicks, draws the orange highlight.
- `Capture/ElementDescriber.cs` – Windows UI Automation finds the control that was clicked (button, menu item, field, tab, link...) and writes the sentence.
  The lookup starts at mouse-down and the click is held for up to 180 ms, so menus, drop-down lists and fields are described as they were *before* the click changed them.
  Web pages get extra handling: Chromium's accessibility is switched on when recording starts, images/labels that the browser reports as "the whole page" are resolved by searching down the page's tree, clicking a checkbox's label is described as the checkbox, and options picked from an open `<select>` list are described as *Select "X" from the "Y" drop-down*.
  In Chrome/Edge the app keeps asking what's under the mouse while it hovers, and re-checks at click time, because Chromium's first answer is a bounding-box guess that's wrong for drop-down menus and pop-overs. Icon-font characters are removed from names, and list items / table cells / panels that are "named" after all their text are described by the text actually under the mouse.
- **Troubleshooting a description:** every recording writes `%TEMP%\GuideRecorder\describe.log` (overwritten on the next recording), showing for each step what UI Automation returned and how the sentence was chosen. It contains on-screen text, so check it before sharing.
- `Export/` – clipboard (CF_HTML + RTF with embedded PNGs), PDF (MigraDoc), HTML.

## Notes

- PDFsharp-MigraDoc is pinned to **6.2.4**, the last MIT-licensed version. 6.5+ is AGPL / commercial, so don't upgrade without checking the license.
- Clicks in apps running as administrator can't be described (or sometimes captured) unless Guide Recorder also runs as administrator.
- Keystrokes aren't recorded, so typed text (including passwords) never lands in a guide. Add "Type ..." steps by hand with the note button.
- Screenshots show whatever is on screen. Check them for customer data before sending a guide.
