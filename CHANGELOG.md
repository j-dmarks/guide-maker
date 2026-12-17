# Changelog

Each version's section becomes its release notes on GitHub. It's also what people see under
"What's new" when Guide Maker offers them the update, so write it for them. Newest first.

## 1.2.1

- Stop recording from any app with `Ctrl+Shift+F10`.
- Fixed: sometimes steps kept being added on their own, all on the spot you'd just clicked. Quick presses on the same spot now go into one step, however many come.
- Fixed: a triple-click (for example, to select a paragraph) was recorded as two steps. It's one step now.
- Fixed: closing the recording bar with Alt+F4, or from the taskbar, hid the bar but carried on recording. It stops recording now.
- Fixed: Guide Maker never deleted the screenshots it keeps in your temp folder while a guide is open, so they piled up. Now a closed guide's screenshots are deleted after two days, the next time Guide Maker starts.

## 1.2.0

- PDF handbooks: **Export > PDF handbook** makes a PDF like a printed handbook, with a coloured band and the guide's title across the top of each page, a contents page with page numbers (click an entry to go there), numbered steps with small screenshots beside them, and tips in shaded boxes. Choose the colour, and add your logo to the contents page, in Settings under **PDF and export**. The original layout is still there as **Export > PDF step by step**.
- Format text: make words **bold**, *italic* or underlined, and add bulleted or numbered lists, in steps, text and tips. Use the buttons that appear under the text, or `Ctrl+B`, `Ctrl+I` and `Ctrl+U`. The formatting shows in emails, web pages and PDFs.
- Sub-sections: smaller headings inside a section, indented under it in a handbook's contents. Add one from the **Add** bar or the **+** button on a step.
- Tips: text in a shaded box with a lightbulb. Add one from the **Add** bar or the **+** button, or click the lightbulb on any text.
- Guides with formatting still open in older versions of Guide Maker, without the formatting.
- Paste screenshots: take a screenshot with `Windows+Shift+S` or `Print Screen`, select a step and press `Ctrl+V`. It becomes a new step after the one you selected, or goes into the selected step if it has no screenshot. Picture files work too: copy them in File Explorer, drag them onto a step, or use **Add: Screenshot**.
- Right-click a screenshot to replace it with one you copied or a picture file, to copy it, or to remove it.
- Text and tips can have a screenshot too: click in one and press `Ctrl+V`.
- Text beside a picture: put a screenshot on the left or right of its text, instead of under it, with the new picture position button on a step, text or tip. Emails, web pages and PDFs show it the same way.
- Record into the middle of a guide: click the **+** button on a step or heading and choose **Record new steps below** (or **above**). The new steps go in that place instead of at the end.
- Fixed: **About Guide Maker** and **Keyboard shortcuts** in the **?** menu opened Help at the top instead of at that part, when Help wasn't already open.

## 1.1.2

- Fixed: Guide Maker closed unexpectedly when you added a saved guide as a section to a guide that already had something in it, such as a section heading.
- After you add saved guides as sections, the list shows the start of the first one you added.

## 1.1.1

- Updating from 1.1.0 or earlier: save your guide before you click **Update now**. Those versions close unexpectedly once the update is in place, and anything not saved is lost. The update itself still works: open Guide Maker again to use the new version.
- Fixed: Guide Maker closed unexpectedly straight after installing an update. From this version on it shows **Restart now** as it should.
- Fixed: on a shared drive, people who had Guide Maker open when someone else updated it could have it close the next time they used something like PDF export.
- The first time a new version opens, it takes a few seconds longer while it unpacks itself.

## 1.1.0

- Dark mode. Guide Maker follows Windows' light or dark setting, and changes when Windows does. To choose for yourself, open Settings and pick Light or Dark under Appearance.
- Guides you copy or export still have a white background in dark mode, so they look the same in emails and PDFs.

## 1.0.0

The first numbered release.

- New name: Guide Maker (was Guide Recorder), and a new look.
- Section headings and text notes, so one guide can cover a task with several parts. Saved guides can be added as sections.
- Settings: a default guide folder and export folder, PDF page size and footer, click highlight colour, and more.
- One-click setup so double-clicking a .guide file opens Guide Maker.
- Help (F1), and Guide Maker now tells you when there's a newer version and updates itself.
- A single exe that opens in about 1.5 seconds from a network share.
