# TwinPane

**English** | [Українська](#українська-версія)

# English version

## 1. Purpose and context

TwinPane is a graphical (not console) dual-pane file manager for Windows 10/11 that follows the workflow of classic Norton Commander-style file managers: keyboard-driven control, two panels, function keys, fast navigation and bulk operations. The project is written in C# (WPF, .NET 8) and uses as few third-party libraries as possible: just two NuGet packages, SkiaSharp (image viewing) and SharpCompress (reading 7z and RAR archives).

The main idea: give users the speed and predictability of keyboard control, together with the advantages of a GUI: DPI scaling, arbitrary fonts, colour schemes and native Unicode.

<img width="1361" height="856" alt="зображення" src="https://github.com/user-attachments/assets/616d768e-8274-404b-9406-6e2efca0dc05" />

<img width="1361" height="856" alt="зображення" src="https://github.com/user-attachments/assets/acc869d0-2f8c-42e5-83c7-39aa57def2c1" />

<img width="1361" height="856" alt="зображення" src="https://github.com/user-attachments/assets/278859ef-216f-42aa-9b48-c54cb25941ce" />




## 2. Goals

**Goals**

- Full keyboard control with hotkeys close to those of classic file managers such as Norton Commander or Far Manager.
- A minimum of third-party dependencies.
- Predictable behaviour of file operations and clear error messages.
- Customisable appearance: colour scheme, font, size.
- A small codebase that is easy to read and extend.


## 3. Architecture

The application is small, so a simple "window → panels → helper classes" scheme is used, without MVVM frameworks. The file operation logic is separated from the UI.

### 3.1. Components

| Component | File | Responsibility |
| --- | --- | --- |
| App | App.xaml(.cs) | Startup, encoding registration, loading of settings and colours before the window is created |
| MainWindow | MainWindow.xaml(.cs) | Two panels, the F-key bar, global hotkeys, orchestration of operations |
| FilePanel | FilePanel.xaml(.cs) | A single panel: list, navigation, sorting, marking, quick search |
| ColumnHeader | ColumnHeader.cs | Column header model: text and sort state (direction arrow) |
| FileItem | FileItem.cs | List item model with change notification for the mark state |
| FileOps | FileOps.cs | Copy, move and delete with progress and cancellation (OpContext; no UI dependency) |
| Dialogs | Dialogs.cs | Input dialog, password prompt, options dialog |
| ArchiveFs | ArchiveFs.cs | Archives as virtual folders: path parsing, listing, extraction (ZIP, 7z, RAR), adding, deleting, renaming (ZIP only); System.IO.Compression and SharpCompress, no UI dependencies |
| IconCache | IconCache.cs | File icons from the Windows shell (SHGetFileInfo) with a cache |
| FileSearch | FileSearch.cs | File search: masks (`FileMask`), walking folders and archives, text search; no UI dependency |
| SearchView | SearchView.xaml(.cs) | The content of the Alt+F7 dialog: search fields, results list filled during the search, go to the result |
| HelpContent | HelpContent.cs | The F1 help content: sections with "keys — description" rows, in the colours of the current scheme (shown by an internal dialog) |
| DialogLayer | DialogLayer.xaml(.cs), DialogStack.cs | Internal dialogs: a layer inside the main window, the stack of open dialogs (no UI dependency) |
| ViewerLayer | ViewerLayer.cs | The viewer layer on top of the panels (F3) and the `IViewerContent` interface |
| TextViewContent | TextViewContent.cs | Layer content: text (UTF-8, UTF-16, cp1251) and hex dump |
| ImageViewer | ImageViewer.cs | Image viewing: SkiaSharp decoding (`ImageViewer`) and layer content with zoom, panning and switching between neighbouring files (`ImageViewContent`) |
| Settings | Settings.cs | AppSettings (JSON) and ThemeManager (themes, fonts) |
| ProgressDialog | ProgressDialog.cs | Progress of an operation with a "Cancel" button, an internal dialog; the button and Esc only ask to cancel, `Finish` closes it |
| Loc | Loc.cs, Lang/\*.json | Loading of language packs, string lookup (Loc.T), language switching, the Loc.Changed event |

### 3.2. Dependencies between components

- MainWindow knows about FilePanel, FileOps, Dialogs and Settings.
- FilePanel knows about FileItem and ThemeManager (only the font change event).
- FileOps does not depend on any UI type, which makes it easy to test.
- Panels notify the window about receiving focus with the PanelActivated event; this is how the window knows which panel is active.
- Loc does not depend on UI types; all components take their texts from it, and MainWindow and FilePanel subscribe to the Loc.Changed event.

### 3.3. Threads

Navigation and list building run on the UI thread. Copy, move and delete are started through Task.Run with a CancellationToken. While an operation is running, input to the main window is blocked (keys, mouse clicks and the mouse wheel are ignored), but the window itself is not disabled: a disabled window would repaint the panels in "inactive" colours. If the operation takes longer than 0.25 s, a ProgressDialog opens; it receives reports through Progress\<OpProgress> (no more often than once every 50 ms). After completion or cancellation the panels are re-read. The file search (Alt+F7) works differently: it has its own window and its own background task (see 6.9).

## 4. Data models

**FileItem** — Name, Ext, FullPath, IsDir, IsUp (the ".." entry), IsDrive, IsHidden, Size, Modified and IsMarked. Only IsMarked changes at runtime, so it is the only property with INotifyPropertyChanged. The IsReal property (neither ".." nor a drive) separates the items that operations are allowed on.

**AppSettings** — Language (language code, default uk), Theme, FontFamily, FontSize, MonoOnly, ShowHidden (show hidden and system files, default no), ShowIcons (file icons, default yes), WindowLeft / WindowTop / WindowWidth / WindowHeight / WindowMaximized (window state) and LeftPath / RightPath (the panel folders at the moment of exit), ArchiveCodePage (encoding of names in old ZIP files: 0 — auto/UTF-8, 866, 1251), ExternalEditor (command line of the editor for F4), ExternalTerminal (command line of the terminal for F2), SearchMask / SearchMatchCase / SearchInArchives (the last values of the search window; the "Containing text" value is not saved). Stored in `%AppData%\TwinPane\settings.json`. Read and write errors are silently ignored and the default values are applied.

**ThemeInfo** — Id, TitleKey (the key of the name in the language pack) and an array of 24 colours in a fixed order.

**OpContext / OpProgress** — a cancellation token, a progress report source, and counters of bytes and items; passed to FileOps, independent of the UI.

**Language pack** — a flat JSON dictionary "key → string"; the language code equals the file name (uk, en), and the language name is stored in the meta.name key.

## 5. Interface and interaction

### 5.1. Window layout

Two equal panels at the top and a bar of ten F1–F10 buttons at the bottom. Each panel consists of three parts: the current path line, the list (columns "Name", "Type", "Size", "Modified") and a bottom summary bar (marked items or information about the current one). The active panel is highlighted with a border. The header of the column the list is sorted by carries an arrow for the direction (▲ ascending, ▼ descending) in the colour of the header text; the state is kept separately for each panel. Sizes in the list are abbreviated (K, M, G, T, for example 1.5M), while the exact size of the current file is in the panel's bottom bar. The "Size" column is no wider than its header (and no narrower than "<DIR>" and "999K"). The drive picker (Alt+F1 / Alt+F2) shows the label, type, size and free space of every drive. The window title shows the application version (taken from `<Version>` in `TwinPane.csproj`), so it is always clear which build is running.

### 5.2. Hotkeys

| Key | Action |
| --- | --- |
| Tab | Switch panel |
| Enter / Backspace / Ctrl+↑ | Open / go one level up |
| ← / → | Cursor to the very top / very bottom of the panel list |
| Insert, Num+, Num−, Num\* | Mark, mark all, unmark, invert |
| Shift+↑ / Shift+↓ | Mark or unmark the current item and move one row up / down |
| Typing letters | Quick search by name (resets after ≈1.2 s) |
| F2 | Open a terminal in the folder of the active panel |
| F3 / F4 / Shift+F4 | View (text, hex, image) / edit in the external editor (Notepad by default) / new file |
| In the image viewer: ← / →, PageUp / PageDown, Home / End | Previous / next image in the folder, first / last |
| In the image viewer: wheel, + / −, 0, 1, double click | Zoom, fit to window, 100 %, toggle "fit / 100 %" |
| F5 / F6 / Shift+F6 | Copy / move / rename |
| F7 | New folder |
| F8, Del / Shift+F8, Shift+Del | To the Recycle Bin / permanently |
| F9 | Options (language, scheme, font, size, hidden files) |
| F10 | Exit |
| Alt+F1, Alt+F2 | Choose a drive for the left / right panel (with size and free space) |
| Alt+F7 | Find files (masks, text inside, archives) |
| Ctrl+F3…F6 | Sort: name, type, date, size (pressing again reverses the direction) |
| Ctrl+G, Ctrl+U, Ctrl+R, Ctrl+\\ | Go to path, swap panels, refresh, drive root |
| Ctrl+T, Ctrl+Num+ / Ctrl+Num− | Next scheme, font size |
| Ctrl+H | Show / hide hidden and system files |
| Enter on .zip / .7z / .rar | Open the archive as a folder (in ZIP, F3, F5, F6, F7, F8, Shift+F4 and Shift+F6 work; in 7z and RAR only F3 and F5) |
| Shift+Enter | Open the current folder in Explorer |
| Esc (in the progress window) | Cancel the current operation |
| Esc, F3, F10 (in the viewer) | Close the viewer layer and return to the panels |

Keys are handled in the window's PreviewKeyDown, so global commands take priority while navigation inside the list stays in the panel. Combinations with Alt and F10 arrive as Key.System, so the code normalises them through SystemKey.

**The F-key bar follows the modifiers.** While Ctrl, Shift or Alt is held, the labels of the bottom bar change to the commands bound to that modifier (Ctrl: sort by name / type / date / size on F3–F6; Shift: new file F4, rename F6, delete permanently F8; Alt: left / right drive F1 / F2, find files F7). Cells without a command stay empty; releasing the key, or switching to another window, restores the usual bar. A click on the bar runs what is written on it at that moment. Keys and labels come from one table (`MainWindow.CreateFKeyCommands`), so they cannot disagree.

### 5.3. Interface languages

All texts live in JSON packs "key → string" (`Lang/uk.json`, `Lang/en.json`) embedded in the exe. The language is chosen in the options (F9); it is applied without a restart, and "Cancel" restores the previous one. The default language is Ukrainian.

An additional language is added by placing a file in `%AppData%\TwinPane\Lang\` (the file name is the language code, for example `de.json`). A file with the code of an existing language overrides only the keys it contains. If a key is missing in the current language, the English text is used, and if that is missing too, the key itself.

<img width="629" height="466" alt="зображення" src="https://github.com/user-attachments/assets/549eef87-fcc2-42cc-abe9-aa3fc87d43ea" />



## 6. Key flows

### 6.1. Navigation

1. The panel receives a path (an empty string means the drive list).
2. The items of the folder are enumerated; inaccessible ones are skipped.
3. The list is sorted: ".." first, then folders, then files by the chosen key.
4. The collection is replaced as a whole (marks are kept if the path is the same); the cursor is placed on the required name (for example, on the folder we just left) or on the first item.
5. If the path has disappeared (deleted externally), the panel climbs up to the nearest existing parent folder.

### 6.2. Copy and move

1. The targets are the marked items, or the current one if nothing is marked.
2. The user enters the destination. For a single item, if the path is not an existing folder, it is treated as a new name (a copy under a different name, or a rename). Otherwise it is the destination folder.
3. For every item that already exists at the destination, a separate prompt is shown: overwrite, skip, or cancel the whole operation. The prompt compares the new and the existing item: two lines with the size and the modification date (the larger size and the newer date are in bold). With several duplicates, "Overwrite all" overwrites the rest without asking and "Skip all" skips the rest without asking (both are offered while more duplicates remain). The prompts come before the operation starts, so nothing is copied until every duplicate has been decided; skipped items stay where they were. For a folder, "overwrite" means merging into the existing one, replacing files with the same names, and "skip" leaves that folder untouched.
4. The operation runs in the background for each item separately, and folders are copied file by file: an error on one file does not abort the rest, and all errors are collected into a list and shown at the end. If something in a folder was not copied, the source folder is not deleted during a move.
5. If the operation takes longer than 0.25 s, a progress window is shown (bytes and "item i of n"); Esc or "Cancel" stops it between 1 MB blocks. A move within the same drive is not included in the volume estimate, because it is a rename.
6. A file is copied to a temporary \*.twinpane-tmp and replaces the target only on success, so cancellation or a failure does not damage an existing file. Folders with the ReparsePoint attribute are skipped during copying.
7. A folder cannot be copied or moved into itself, and a file cannot be copied or moved onto itself, even through a different path (a junction, `subst` or a network alias): the file system's identifiers are compared (`FileIdentity`). Moving a folder within one drive is done by renaming, between drives by copying followed by deletion. If some files were skipped during a move, the source folder is not deleted.
8. A change of only the letter case of a name is performed through a temporary name.

### 6.3. Deletion

Regular deletion sends items to the Recycle Bin through Microsoft.VisualBasic.FileIO (a built-in part of .NET, not a third-party package). Permanent deletion clears the read-only attribute and deletes items without the Recycle Bin; folders are deleted file by file, errors on individual files are collected, and the rest continues to be deleted. Symbolic links and junctions are deleted as links, without entering them. A confirmation is shown before any deletion. After deletion the cursor returns to the same position in the list. The progress window allows cancelling the deletion between items; what has already been deleted is not restored.

### 6.4. File viewing and the viewer layer

F3 on a file opens the **viewer layer** (`ViewerLayer`): a control in `MainWindow` that lies on top of both panels over their full area. The F-key bar stays visible, with only "Close" on F3 and F10 remaining on it. The layer content is an implementation of `IViewerContent`: `TextViewContent` (text and hex) or `ImageViewContent` (images). The layer title shows the file path (for an image, of the current one).

- **Keys.** Esc, F3 and F10 close the layer; the other keys are handled by the content (←/→, +/−, 0, 1 for images; for text, scrolling and copying are done by the `TextBox` itself). While the layer is open, keys do not reach the panels: `Window_PreviewKeyDown` first hands them to the layer and returns, and clicking the F-key bar only works for "close". Alt+F4 closes the application.
- **Focus.** The panels do not lose "activity" when the layer opens: the same panel stays active, and focus returns to it after the layer closes. For a file from an archive, the layer is shown after extraction to a temporary folder, and the title shows the virtual path.
- **Asynchrony.** Opening the layer is `await OpenViewerAsync(...)`: the method completes after the layer is closed and returns the last viewed image (the panel cursor moves to it).
- **Why a layer and not a window.** There are no window-ordering problems (a password dialog under the progress window) and no focus jumps between windows, no extra button on the taskbar, and the viewer resizes with the window and uses the same fonts and colours. The cost: the viewer cannot be moved to another monitor and several cannot be opened at once.

For text, no more than 4 MB is read. The encoding is determined as follows: a UTF-16 BOM; otherwise the presence of null bytes in the first 8 KB (then a hex dump of the first 64 KB); otherwise strict UTF-8 with a fallback to windows-1251.
<img width="1186" height="713" alt="screenshot" src="https://github.com/user-attachments/assets/b9c5384a-f023-48e9-826a-1778e3cdfc25" />


### 6.5. Image viewing

F3 on a file with the extension png, jpg, jpeg, jpe, jfif, gif, bmp, webp, ico or wbmp opens the image viewer in the layer instead of the text one. The file is read completely and decoded by SkiaSharp on a background thread, so the interface is not blocked; the result is converted to a frozen BitmapSource. The EXIF orientation of photos is taken into account. For an animated GIF the first frame is shown.

By default the image is fitted to the window (without enlarging beyond 100 %). The zoom is changed with the mouse wheel around the cursor and with the +/− keys, and panning is done by dragging. The ←/→ keys switch between the images of the current folder in panel order, and after closing, the panel cursor is placed on the last viewed one. A file with an unknown or damaged format produces a message inside the layer.

<img width="1466" height="911" alt="screenshot" src="https://github.com/user-attachments/assets/407666d8-e967-41ef-8c33-8ad1182e8a0b" />


### 6.6. Session persistence

When the window is closed (F10, Alt+F4, the close button, Windows session end), the window size and position (for a maximised window, its normal bounds and the "maximised" flag) and the folders of both panels are written to `settings.json`. An empty path means the panel was showing the drive list.

On startup the window returns to the saved place, but only if it still falls sufficiently on screen (a monitor may have been disconnected); otherwise the default size applies. For each panel the saved folder is used, or, if it no longer exists, the nearest existing parent; without saved data the panel opens the home folder. Network paths (UNC and mapped drives) are not restored: checking an unavailable resource could hang startup, so the panel opens the home folder.

### 6.7. ZIP as a virtual folder

The path to the contents of an archive looks like a regular one: `C:\folder\a.zip\inner\path`. Path parsing (`ArchiveFs.TrySplit`) looks among its components for a file with the .zip extension; thanks to this, the same navigation, Backspace, Ctrl+G, path persistence and "swap panels" work. Folders in the archive are derived from entry names, so even folders without an entry of their own are shown. For each archive item, `FileItem` stores `EntryName` (the entry name with `/`).

- **Viewing and opening.** F3 and Enter on a file extract it to `%TEMP%\TwinPane` (with progress and cancellation) and show it in the viewer or open it with the default program. The temporary folder is cleaned at startup and exit. Editing (F4) inside an archive is forbidden: the changes would not return to the archive.
- **Extraction (F5/F6 from an archive to disk).** Entry names are checked for escaping the destination folder: names with `.`, `..` or a colon are not extracted. Files are written through a temporary file. When moving out of an archive, only fully processed items are deleted.
- **Adding (F5/F6 from disk to an archive).** Folders are added recursively; links and junctions are skipped. An archive (or the folder that contains it) cannot be added into itself. By specifying the path to an existing .zip in the prompt, files can be added to it even from a panel that shows a regular folder. Between archives (or within one) copying goes through a temporary folder.
- **Deleting, renaming, F7, Shift+F4.** Deleting from an archive is irreversible (there is no Recycle Bin) and requires confirmation. Renaming a folder changes the names of all its entries. F7 creates a folder entry, Shift+F4 an empty file.
- **Safety of changes.** Any change is performed on a copy of the archive (`*.twinpane-tmp` next to it), which replaces the original only on success, so cancellation or a failure does not damage the archive.
- **Name encoding.** New entries are written in UTF-8. For old archives without the UTF-8 flag (cp866, cp1251) the name encoding can be chosen in the options; the chosen encoding applies to the whole archive, so for modern UTF-8 archives it should be left at "Auto".
- **7z and RAR (read-only).** Opened the same way as ZIP, through SharpCompress: navigation, F3, Enter on a file and copying (F5) to the neighbouring panel work. Moving, adding, deleting, renaming and creating in such archives are forbidden and produce a "read-only" message. The name encoding from the options also applies to RAR (7z stores names in Unicode). Files from "solid" 7z and RAR archives are extracted slowly: to get one file, the whole block up to it has to be unpacked (7-Zip works the same way). So that this does not look like a hang, when extracting from such archives the progress is counted by the volume of the archive itself that has been read (`OpContext.SourceProgress`, `ProgressFileStream`), and cancellation works even in the middle of a long extraction, because every read of the archive checks the cancellation token. Several files from a solid archive are extracted one by one, and each reads the block from the beginning.
- **Encrypted archives.** A ZIP with encrypted entries is opened through SharpCompress (regular ZIPs with the built-in tools). File names in ZIP are not encrypted, so the list is visible immediately; in 7z and RAR with encrypted names the password is needed already when entering the archive. The password is requested not by an exception but by calling `ArchivePasswords.Provider`: `ArchiveFs` itself asks for the password where it is needed (when opening the archive or when reading the first encrypted entry), and the operation continues without a restart. The Provider is registered by `MainWindow`; from a background thread it shows the dialog through `Dispatcher.Invoke`, and the dialog's owner is the active window (including the progress window). While the password dialog is open, the progress window is not shown (it would pop up over the dialog), and if it is already visible, it becomes the dialog's owner. Declining in the dialog is an `OperationCanceledException`, i.e. an ordinary cancellation of the operation. The password is stored only in memory for the duration of the session, separately for each archive. A wrong password is detected by a trial read of the start of an entry (the `DecryptionGuardStream` stream); the prompt is then repeated with a corresponding message. If a decryption error occurs later, the password is forgotten and the user sees an ordinary read error with a hint. Encrypted ZIPs are not modified: rewriting through .NET could corrupt the encrypted entries.
- **ZIP limitations.** Encrypted ZIPs can only be read; the contents of an added file are held in memory by .NET until the write completes (files over 2 GB cannot be added); the whole archive is copied for changes.

### 6.8. Folder size and file icons

- **Folder size.** F3 on a folder calculates its size including subfolders (`FileOps.MeasureDirectory`; for a folder in an archive, `ArchiveFs.MeasureDirectory`). The calculation runs in the background with a progress window that shows intermediate totals, and it can be cancelled. Links and junctions are not traversed, and inaccessible items are skipped and shown on a separate line. The result (size, number of files and subfolders) is shown in the window and stays in the "Size" column in place of `<DIR>`. The panel remembers the calculated sizes while it is refreshed in the same folder (changing sorting, Ctrl+R), and when moving to another folder or after copying, moving or deleting they are reset. Sorting by size takes the calculated folder sizes into account.
- **File icons.** The icon for the "Name" column is taken from the Windows shell (`SHGetFileInfo`) and cached (`IconCache`). An icon by extension is obtained without touching the file, so it does not slow things down even on network drives; custom icons are read from disk only for .exe, .lnk, .ico, .scr, .cur (not for files inside archives). For drives, the standard shell icons by drive type are used (fixed, removable, network, optical), and for folders and the ".." entry, the folder icon. The icon size equals the panel font size. Turning icons off in the options removes the icons and the column reserved for them.

### 6.9. File search

Alt+F7 opens the search dialog (internal, stretched over the whole window; its content is `SearchView`) with the fields "File mask", "Containing text" and "Search in", the options "Match case" and "Look inside archives (names only)", and a results list that fills while the search is running. The search starts from the folder of the active panel (which may also be a folder inside an archive); if the panel shows the drive list, the field is empty, and an empty field means "all fixed drives". All the logic lives in `FileSearch.cs` and does not depend on the UI.

- **Masks** (`FileMask`). As in Far: `*` — any number of characters, `?` — exactly one; several masks are separated by a comma or semicolon; everything after `|` is an exclusion (`*.cs,*.xaml|*.g.cs`). An empty mask and `*.*` match all names, even those without a dot. Case is ignored and the mask is checked against the name only. Folders are matched by the mask too, so `doc*` finds both files and folders.
- **Text.** If "Containing text" is filled in, only files that contain it are returned (folders are not). The encoding is chosen per file: UTF-16 by BOM; null bytes in the first 8 KB mean a binary file, which is skipped (UTF-16 without a BOM counts as binary too); otherwise UTF-8, and for text with non-ASCII letters windows-1251 as well. A file is read in blocks of 64K characters that overlap at the joint, so a word on a block boundary is not lost, cancellation works even inside a large file, and files opened by other programs can be read.
- **Archives.** With "Look inside archives" the mask is checked against the names of entries in ZIP, 7z and RAR (including folders that exist only as part of an entry path). The contents of entries are not searched, so the option has no effect together with text, and the checkbox is disabled. The search never shows a password prompt: an archive with encrypted names and an unknown password is skipped and counted (`ArchivePasswords.NoPrompt` turns the request into a cancellation); a password already entered in this session is used.
- **Traversal.** Iterative (no recursion), folders in alphabetical order. Links and junctions (ReparsePoint) are not entered. Hidden and system items are skipped unless showing them is turned on (Ctrl+H, options). Inaccessible folders and files are skipped and counted, and the count is shown in the status line.
- **Threads and results.** The search runs in `Task.Run`; hits go into a `ConcurrentQueue`, and a timer (≈120 ms) moves them into the list on the UI thread, so thousands of hits do not freeze the window. The status line shows which folder is being scanned. Esc (or the "Stop" button) stops the search, a second Esc closes the dialog; closing the dialog during a search cancels it.
- **Go to.** Enter, a double click or "Go to" closes the dialog, and the active panel navigates to the folder of the found item (including inside an archive) and puts the cursor on it.
- **Persistence.** The mask and both options are stored in `settings.json` (`SearchMask`, `SearchMatchCase`, `SearchInArchives`). The "Containing text" value lives only until the application exits.

### 6.10. External editor

F4 and Shift+F4 open the file in an external editor. It is set in the "Editor (F4)" field of the options (F9) as a command line `program [arguments]` (`AppSettings.ExternalEditor`); the "…" button opens a program picker. An empty field means Notepad.

- **File path.** `{file}` is replaced with the path in quotes (case-insensitive, may be repeated; `"{file}"` already in quotes is not doubled). Without `{file}` the path is appended. Examples: `notepad++.exe`, `code -g {file}`, `"C:\Tools\Edit.exe" /open {file}`.
- **Parsing the program** (`ExternalEditor.Build`). The program is either quoted, or an existing file (even with spaces in an unquoted path), or the first word of the line. Environment variables (`%ProgramFiles%`) are expanded in the setting, but not in the file path.
- **Starting.** Through the shell (`UseShellExecute`), so `.bat`/`.cmd` files work; the working directory is the file's folder. A name without a path (`code`, `notepad++`) is resolved first (`ProgramLocator`): system folders, `PATH`, then the registered "App Paths", never the file's folder, so a stray file lying there is not started. A start failure is reported with the editor's name and a hint to check the options.
- **Persistence.** The value is stored in `settings.json` on "OK" (on "Cancel" the previous one stays). Files inside archives still cannot be edited.

### 6.11. Internal dialogs

Dialogs are shown not as separate windows but as a `DialogLayer` inside the main window: a dimmed backdrop over the whole window and a card in the colours of the current scheme (with the same font as the panels). So they look the same in every scheme (unlike the system `MessageBox`, which stayed light in the dark scheme), their buttons use the application's language, and they create no extra windows. For this the layer has its own styles for buttons, input fields, check boxes, drop-down lists and the progress bar, all taking their colours from the scheme.

- **What is internal.** Everything except the two system dialogs below: messages (`Dialogs.Message`), Yes / No questions (`Dialogs.Confirm`: delete to the Recycle Bin — Enter means "Yes", delete permanently — "No"), the string prompt (`Dialogs.Prompt`), the prompt for an existing item (`AskOverwrite`), the archive password prompt, the progress of an operation (`ProgressDialog`), the options (`Dialogs.Options`) the help (`Dialogs.Help`, its content is `HelpContent`) and the file search (`Dialogs.Search`, its content is `SearchView`). The program picker (`OpenFileDialog`) and the emergency message about an unhandled exception stay system dialogs.
- **Two ways to show.** `Show` waits for the answer in a nested message loop (`DispatcherFrame`), like `ShowDialog`, so `Dialogs.Prompt(...)` simply returns the value; from a background thread the call is moved to the UI thread. `Open` only shows the dialog and returns a `DialogHandle` (title, buttons, `Close`, `Wait`): this is how the progress works while the operation runs, and the options wait for the answer through `Wait` and change their captions when the language changes.
- **The stack.** Several dialogs can be open at once (`DialogStack`): a password prompt lies on top of the progress. If the progress is not shown yet but a password prompt is already open, the progress waits (`_prompting`) so as not to cover the prompt.
- **Keys and mouse.** Esc cancels the top dialog, Enter presses the default button (in an input field) or the focused one; Tab does not leave the card. In an open `ComboBox` list, Esc and Enter belong to the list. A dialog may have keys of its own (help: arrows, PgUp/PgDn, Home/End scroll, F1 closes). While a dialog is open the main window handles no keys, and the backdrop takes the mouse; during an operation (`_busy`) clicks on the dialog itself are let through, otherwise the operation could not be cancelled and a password prompt could not be answered.
- **The focus always stays in the dialog.** While a dialog is open, `FilePanel.FocusCurrent` does nothing (including its deferred call that was queued before the dialog appeared: that is how, after a cancelled operation, the panel took the focus away from the message and Enter opened files under it). If the focus still ends up outside the dialog, the main window brings it back (`DialogLayer.FocusTop`), hands the key to the dialog (`ProcessKey`) and does not let it reach the panel.
- **Progress.** The "Cancel" button (`Closes: false`) and Esc only ask the operation to stop and disable the button; `Finish` closes the dialog when the operation has really ended. A forced close (the window is closing) stops the operation too.
- **Options.** Changes (scheme, font, language) are visible at once; "Cancel" and Esc restore everything, "OK" saves (together with the external editor).
- **Closing the window.** `OnClosing` closes all dialogs forcibly (`CancelAll`) so that calls waiting for an answer do not hang.
- **Search.** `Dialogs.Search` opens a large dialog (`fill`) over the whole window. Enter in the fields starts the search (it is the default button), Enter in the results list goes to the selected result; Esc first stops the search, then closes the dialog. The "folder not found" message goes to the dialog's status line.

### 6.12. External terminal

F2 opens a terminal in the folder of the active panel (inside an archive: in the folder that holds the archive; in the drive list: in the home folder). It is set in the "Terminal (F2)" field of the options as a command line `program [arguments]` (`AppSettings.ExternalTerminal`).

- **Default.** An empty field means Windows Terminal, or Windows PowerShell if it is not installed.
- **Folder.** The working directory is always set; `{dir}` is replaced with the quoted folder path for programs that need it as an argument. Windows Terminal ignores the working directory, so `wt` without arguments gets `-d .`; with your own arguments add it yourself (`wt -d . -p "Command Prompt"`).
- **Finding the program.** Like the editor (6.10), a name without a path is resolved by `ProgramLocator` and never taken from the folder of the panel.

## 7. Colour schemes and fonts

- All colours are defined as named application resources (DynamicResource), so changing the scheme updates the interface without a restart.
- Drop-down menus (the drive picker, Alt+F1 / Alt+F2) are drawn in the colours of the scheme as well: `ContextMenu` and `MenuItem` have their own styles in `App.xaml` (the highlighted item uses the cursor colours, the current drive has a check mark).
- The list colours items by kind: folders (`DirFg`), executables and scripts .exe, .bat, .cmd (`ExecFg`, a contrasting green), archives zip, 7z, rar, tar, gz, tgz, bz2, xz, zst, cab and similar (`ArchiveFg`, red), hidden and system items (`HiddenFg`), marked items (`MarkFg`). The more specific colour wins: a hidden .exe is shown as hidden, a marked archive as marked, and the cursor row always uses the cursor colours. The search results use the same colours. In the Light scheme the colour of marked items is purple, so that it cannot be confused with the red of archives.
- Built-in schemes: **Classic** (blue, like Norton Commander, the default), **Light**, **Dark** and **Like Windows** (light or dark is chosen according to the system setting).
- The font and size are set on the main window and inherited by all elements. After a change, the panels recalculate column widths in "characters" of the chosen font.
- The selector (cursor) is shown only in the active panel; in the inactive one the selected row is not highlighted; the active panel is additionally marked by a border.
- The size column is aligned with spaces, so by default the list contains only monospaced fonts (determined by comparing the widths of the letters "i" and "W").
- Scroll bars have their own template that takes colours from the scheme.
- The options dialog applies changes immediately; "Cancel" restores the previous values, "OK" saves.

## 8. Error handling and security

- Inaccessible folders and files produce a message rather than a crash; the panel stays where it was.
- Errors of file operations are accumulated and shown together (no more than ten lines).
- Unexpected exceptions in background commands and on the UI thread are caught and shown in a message instead of terminating the application.
- Deletion is reversible by default (Recycle Bin); irreversible deletion requires a separate combination (Shift) and confirmation.
- Files are opened through the Windows shell (ShellExecute), so the behaviour matches Explorer.
- The application does not require administrator rights and makes no network requests.
- Archive passwords are stored only in memory for the duration of the session and are not written to disk (including settings.json).

## 9. Performance

- The list uses ListView virtualisation, so large folders do not create thousands of visual elements.
- A folder is read synchronously on the UI thread. For very large folders and network drives this can cause short "freezes". %%(TODO: Switch to asynchronous reading with gradual list population)%%
- Copying goes file by file in 1 MB chunks, with a cancellation check between chunks.


---


# Українська версія

[English](#english-version) | **Українська**

## 1. Мета і контекст

TwinPane — графічний (не консольний) двопанельний файловий менеджер для Windows 10/11, який повторює робочий процес класичних файлменеджерів NortonCommander: керування з клавіатури, дві панелі, функціональні клавіші, швидка навігація та масові операції. Проект написаний на C# (WPF, .NET 8) і використовує мінімум сторонніх бібліотек: два NuGet-пакети: SkiaSharp (перегляд зображень) і SharpCompress (читання архівів 7z і RAR).

Головна ідея: дати користувачам швидкість і передбачуваність клавіатурного керування, але з перевагами GUI: масштабування за DPI, довільні шрифти, кольорові схеми, нативний Unicode.

<img width="1361" height="856" alt="зображення" src="https://github.com/user-attachments/assets/616d768e-8274-404b-9406-6e2efca0dc05" />

<img width="1361" height="856" alt="зображення" src="https://github.com/user-attachments/assets/acc869d0-2f8c-42e5-83c7-39aa57def2c1" />

<img width="1361" height="856" alt="зображення" src="https://github.com/user-attachments/assets/278859ef-216f-42aa-9b48-c54cb25941ce" />


## 2. Цілі

**Цілі**

- Повне керування з клавіатури з гарячими клавішами, близькими до класичних файлменеджерів NortonCommander чи Far Manager.
- Мінімум сторонніх залежностей.
- Передбачувана поведінка файлових операцій і зрозумілі повідомлення про помилки.
- Налаштовуваний вигляд: кольорова схема, шрифт, розмір.
- Невеликий код, який легко читати й розширювати.


## 3. Архітектура

Застосунок невеликий, тому використано просту схему «вікно → панелі → допоміжні класи» без MVVM-каркасів. Логіка файлових операцій відокремлена від інтерфейсу.

### 3.1. Компоненти

| Компонент | Файл | Відповідальність |
| --- | --- | --- |
| App | App.xaml(.cs) | Запуск, реєстрація кодувань, завантаження налаштувань і кольорів до створення вікна |
| MainWindow | MainWindow.xaml(.cs) | Дві панелі, смуга F-клавіш, глобальні гарячі клавіші, оркестрація операцій |
| FilePanel | FilePanel.xaml(.cs) | Одна панель: список, навігація, сортування, позначення, швидкий пошук |
| ColumnHeader | ColumnHeader.cs | Модель заголовка колонки: текст і стан сортування (стрілка напряму) |
| FileItem | FileItem.cs | Модель елемента списку з сповіщенням про зміну позначення |
| FileOps | FileOps.cs | Копіювання, переміщення, видалення з прогресом і скасуванням (OpContext; без залежності від UI) |
| Dialogs | Dialogs.cs | Діалог введення, запит пароля, діалог опцій |
| ArchiveFs | ArchiveFs.cs | Архіви як віртуальні каталоги: розбір шляху, список, розпакування (ZIP, 7z, RAR), додавання, видалення, перейменування (лише ZIP); System.IO.Compression і SharpCompress, без залежностей від UI |
| IconCache | IconCache.cs | Значки файлів із оболонки Windows (SHGetFileInfo) з кешем |
| FileSearch | FileSearch.cs | Пошук файлів: маски (`FileMask`), обхід каталогів і архівів, пошук тексту; без залежності від UI |
| SearchView | SearchView.xaml(.cs) | Вміст діалогу Alt+F7: поля пошуку, список результатів, що наповнюється під час пошуку, перехід до знайденого |
| HelpContent | HelpContent.cs | Вміст довідки (F1): розділи з рядками «клавіші — опис» у кольорах поточної схеми (показується внутрішнім діалогом) |
| DialogLayer | DialogLayer.xaml(.cs), DialogStack.cs | Внутрішні діалоги: шар у головному вікні, стек відкритих діалогів (без залежності від UI) |
| ViewerLayer | ViewerLayer.cs | Шар переглядача поверх панелей (F3) та інтерфейс `IViewerContent` |
| TextViewContent | TextViewContent.cs | Вміст шару: текст (UTF-8, UTF-16, cp1251) і hex-дамп |
| ImageViewer | ImageViewer.cs | Перегляд зображень: декодування SkiaSharp (`ImageViewer`) і вміст шару з масштабом, зсувом і перемиканням сусідніх файлів (`ImageViewContent`) |
| Settings | Settings.cs | AppSettings (JSON) і ThemeManager (теми, шрифти) |
| ProgressDialog | ProgressDialog.cs | Прогрес операції з кнопкою «Скасувати», внутрішній діалог; кнопка й Esc лише просять скасувати, закриває його `Finish` |
| Loc | Loc.cs, Lang/\*.json | Завантаження мовних пакетів, пошук рядка (Loc.T), перемикання мови, подія Loc.Changed |

### 3.2. Залежності між компонентами

- MainWindow знає про FilePanel, FileOps, Dialogs і Settings.
- FilePanel знає про FileItem і ThemeManager (лише подія зміни шрифта).
- FileOps не залежить від жодного UI-типу, тому його легко тестувати.
- Панелі повідомляють вікно про отримання фокуса подією PanelActivated; так вікно знає, яка панель активна.
- Loc не залежить від UI-типів; тексти з нього беруть усі компоненти, а на подію Loc.Changed підписані MainWindow і FilePanel.

### 3.3. Потоки

Навігація та побудова списку виконуються в UI-потоці. Копіювання, переміщення та видалення запускаються через Task.Run із CancellationToken. На час виконання ввід у головному вікні блокується (клавіші, клік і колесо миші ігноруються), але саме вікно не вимикається: вимкнене вікно перефарбовувало б панелі в «неактивні» кольори; якщо операція триває довше 0,25 с, відкривається ProgressDialog, який отримує звіти через Progress\<OpProgress> (не частіше ніж раз на 50 мс). Після завершення або скасування панелі перечитуються. Пошук файлів (Alt+F7) працює інакше: у нього власне вікно й власне фонове завдання (див. 6.9).

## 4. Моделі даних

**FileItem** — Name, Ext, FullPath, IsDir, IsUp (запис «..»), IsDrive, IsHidden, Size, Modified та IsMarked. Тільки IsMarked змінюється під час роботи, тому лише вона має INotifyPropertyChanged. Властивість IsReal (не «..» і не диск) відділяє елементи, з якими дозволено операції.

**AppSettings** — Language (код мови, типово uk), Theme, FontFamily, FontSize, MonoOnly, ShowHidden (показувати приховані та системні файли, типово ні), ShowIcons (значки файлів, типово так), WindowLeft / WindowTop / WindowWidth / WindowHeight / WindowMaximized (стан вікна) та LeftPath / RightPath (каталоги панелей на момент виходу), ArchiveCodePage (кодування імен у старих ZIP: 0 — авто/UTF-8, 866, 1251), ExternalEditor (командний рядок редактора для F4), ExternalTerminal (командний рядок термінала для F2), SearchMask / SearchMatchCase / SearchInArchives (останні значення вікна пошуку; текст «Містить» не зберігається). Зберігається у файлі `%AppData%\TwinPane\settings.json`. Помилки читання й запису мовчки ігноруються, застосовуються значення за замовчуванням.

**ThemeInfo** — Id, TitleKey (ключ назви в мовному пакеті) та масив із 24 кольорів у фіксованому порядку.

**OpContext / OpProgress** — токен скасування, джерело звітів про прогрес і лічильники байтів та елементів; передаються у FileOps, не залежать від UI.

**Мовний пакет** — плоский JSON-словник «ключ → рядок»; код мови дорівнює імені файлу (uk, en), назва мови лежить у ключі meta.name.

## 5. Інтерфейс і взаємодія

### 5.1. Розмітка вікна

Дві рівні панелі зверху і смуга з десяти кнопок F1–F10 унизу. Кожна панель складається з трьох частин: рядок поточного шляху, список (колонки «Ім'я», «Тип», «Розмір», «Змінено») і нижня смуга зі зведенням (позначені елементи або відомості про поточний). Активну панель виділяє рамка. Заголовок колонки, за якою відсортовано список, має стрілку напряму (▲ за зростанням, ▼ за спаданням) кольору тексту заголовка; стан зберігається окремо для кожної панелі. Розміри в списку скорочено (K, M, G, T, наприклад 1.5M), а точний розмір поточного файлу видно в нижньому рядку панелі. Колонка «Розмір» не ширша за свій заголовок (і не вужча за «<DIR>» та «999K»). Вибір диска (Alt+F1 / Alt+F2) показує для кожного диска мітку, тип, розмір і вільне місце. У заголовку вікна показано версію застосунку (з `<Version>` у `TwinPane.csproj`), тож завжди видно, яка збірка запущена.

### 5.2. Гарячі клавіші

| Клавіша | Дія |
| --- | --- |
| Tab | Перемкнути панель |
| Enter / Backspace / Ctrl+↑ | Відкрити / на рівень вгору |
| ← / → | Курсор на самий верх / самий низ списку панелі |
| Insert, Num+, Num−, Num\* | Позначити, позначити всі, зняти, інвертувати |
| Shift+↑ / Shift+↓ | Позначити або зняти позначення з поточного елемента й перейти на рядок вгору / вниз |
| Набір літер | Швидкий пошук по імені (скидається через ≈1,2 с) |
| F2 | Відкрити термінал у каталозі активної панелі |
| F3 / F4 / Shift+F4 | Перегляд (текст, hex, зображення) / редагування у зовнішньому редакторі (за замовчуванням Блокнот) / новий файл |
| У переглядачі зображень: ← / →, PageUp / PageDown, Home / End | Попереднє / наступне зображення каталогу, перше / останнє |
| У переглядачі зображень: колесо, + / −, 0, 1, подвійний клік | Масштаб, вмістити у вікно, 100 %, перемикання «вмістити / 100 %» |
| F5 / F6 / Shift+F6 | Копіювати / перемістити / перейменувати |
| F7 | Новий каталог |
| F8, Del / Shift+F8, Shift+Del | У кошик / назавжди |
| F9 | Опції (мова, схема, шрифт, розмір, приховані файли) |
| F10 | Вихід |
| Alt+F1, Alt+F2 | Вибір диска для лівої / правої панелі (з розміром і вільним місцем) |
| Alt+F7 | Пошук файлів (маски, текст усередині, архіви) |
| Ctrl+F3…F6 | Сортування: ім'я, тип, дата, розмір (повторне натискання змінює напрямок) |
| Ctrl+G, Ctrl+U, Ctrl+R, Ctrl+\\ | Перейти за шляхом, поміняти панелі місцями, оновити, корінь диска |
| Ctrl+T, Ctrl+Num+ / Ctrl+Num− | Наступна схема, розмір шрифта |
| Ctrl+H | Показати / сховати приховані та системні файли |
| Enter на .zip / .7z / .rar | Відкрити архів як каталог (у ZIP працюють F3, F5, F6, F7, F8, Shift+F4, Shift+F6; у 7z і RAR — лише F3 і F5) |
| Shift+Enter | Відкрити поточний каталог у Провіднику |
| Esc (у вікні прогресу) | Скасувати поточну операцію |
| Esc, F3, F10 (у переглядачі) | Закрити шар переглядача й повернутися до панелей |

Клавіші обробляються в PreviewKeyDown вікна, тож глобальні команди мають пріоритет, а навігація всередині списку лишається в панелі. Комбінації з Alt і F10 надходять як Key.System, тому код нормалізує їх через SystemKey.

**Рядок F-клавіш стежить за модифікаторами.** Поки утримується Ctrl, Shift або Alt, підписи нижнього рядка змінюються на команди цього модифікатора (Ctrl: сортування за ім'ям / типом / датою / розміром на F3–F6; Shift: новий файл F4, перейменувати F6, видалити назавжди F8; Alt: лівий / правий диск F1 / F2, пошук файлів F7). Клітинки без команди лишаються порожніми; після відпускання клавіші або переходу в інше вікно повертається звичайний рядок. Клік по рядку виконує те, що на ньому зараз написано. Клавіші й підписи беруться з однієї таблиці (`MainWindow.CreateFKeyCommands`), тож розійтися вони не можуть.

### 5.3. Мови інтерфейсу

Усі тексти лежать у JSON-пакетах «ключ → рядок» (`Lang/uk.json`, `Lang/en.json`), вшитих в exe. Мову обирають в опціях (F9); вона застосовується без перезапуску, а «Скасувати» повертає попередню. Типова мова — англійська.

Додаткову мову підключають файлом у `%AppData%\TwinPane\Lang\` (ім'я файлу — код мови, наприклад `de.json`). Файл із кодом наявної мови перекриває лише ті ключі, які в ньому є. Якщо ключа немає в поточній мові, береться англійський текст, а якщо немає й його — сам ключ.

<img width="633" height="469" alt="зображення" src="https://github.com/user-attachments/assets/a6071f88-e9be-480e-80d1-7024d00e534b" />


## 6. Ключові потоки

### 6.1. Навігація

1. Панель отримує шлях (порожній рядок означає список дисків).
2. Перелічуються елементи каталогу, недоступні пропускаються.
3. Список сортується: «..» першим, далі каталоги, потім файли за обраним ключем.
4. Колекція замінюється цілком (позначення зберігаються, якщо шлях той самий); курсор ставиться на потрібне ім'я (наприклад, на каталог, з якого щойно вийшли) або на перший елемент.
5. Якщо шлях зник (видалено ззовні), панель піднімається до найближчого існуючого батьківського каталогу.

### 6.2. Копіювання та переміщення

1. Цілі беруться з позначених елементів, а якщо їх немає — з поточного.
2. Користувач вводить призначення. Для одного елемента, якщо шлях не є існуючим каталогом, він трактується як нове ім'я (копія з іншою назвою або перейменування). Інакше це каталог призначення.
3. Про кожен елемент, що вже є у призначенні, питається окремо: перезаписати, пропустити або скасувати всю операцію. Запит порівнює новий і наявний елементи: два рядки з розміром і датою зміни (більший розмір і новіша дата виділені жирним). Коли дублікатів кілька, «Перезаписати все» перезаписує решту без запитів, а «Пропустити все» так само пропускає решту (обидві кнопки є, поки лишаються ще дублікати). Запити йдуть до початку операції, тож нічого не копіюється, доки про всі дублікати не вирішено; пропущені елементи лишаються на місці. Для каталогу «перезаписати» означає злити його з наявним із заміною файлів з однаковими іменами, а «пропустити» — не чіпати цей каталог.
4. Операція виконується у фоні для кожного елемента окремо, а каталоги копіюються файл за файлом: помилка одного файлу не обриває решту, усі помилки збираються в список і показуються наприкінці. Якщо в каталозі щось не скопійовано, при переміщенні вихідний каталог не видаляється.
5. Якщо операція триває довше 0,25 с, показується вікно прогресу (байти та «елемент i з n»); Esc або «Скасувати» зупиняє її між блоками по 1 МБ. Переміщення в межах одного диска в оцінку обсягу не входить, бо це перейменування.
6. Файл копіюється в тимчасовий \*.twinpane-tmp і підміняє ціль лише після успіху, тож скасування чи збій не псують наявний файл. Каталоги з атрибутом ReparsePoint під час копіювання пропускаються.
7. Каталог не можна скопіювати або перемістити сам у себе, а файл — на самого себе, навіть іншим шляхом (junction, `subst`, мережевий псевдонім): порівнюються ідентифікатори файлової системи (`FileIdentity`). Переміщення каталогу в межах одного диска виконується перейменуванням, між дисками — копіюванням із наступним видаленням. Якщо під час переміщення якісь файли були пропущені, вихідний каталог не видаляється.
8. Зміна лише регістру імені виконується через тимчасове ім'я.

### 6.3. Видалення

Звичайне видалення відправляє елементи в кошик через Microsoft.VisualBasic.FileIO (вхідна частина .NET, не сторонній пакет). Видалення назавжди знімає атрибут «лише читання» і видаляє елементи без кошика; каталоги видаляються файл за файлом, помилки окремих файлів збираються, а решта видаляється далі. Символьні посилання та junction видаляються як посилання, без входу всередину. Перед будь-яким видаленням показується підтвердження. Після видалення курсор повертається на ту саму позицію у списку. Вікно прогресу дозволяє скасувати видалення між елементами; уже видалене не відновлюється.

### 6.4. Перегляд файлів і шар переглядача

F3 на файлі відкриває **шар переглядача** (`ViewerLayer`): це елемент керування в `MainWindow`, який лежить поверх обох панелей на всю їхню площу. Рядок F-клавіш лишається видимим, на ньому залишаються лише «Закрити» на F3 і F10. Вміст шару — реалізація `IViewerContent`: `TextViewContent` (текст і hex) або `ImageViewContent` (зображення). Заголовок шару показує шлях файлу (для зображення — поточного).

- **Клавіші.** Esc, F3 і F10 закривають шар; решту клавіш обробляє вміст (для зображень ←/→, +/−, 0, 1; для тексту прокрутку й копіювання виконує сам `TextBox`). Поки шар відкрито, клавіші не доходять до панелей: `Window_PreviewKeyDown` спершу віддає їх шару й повертається, а клацання по рядку F-клавіш діє лише для «закрити». Alt+F4 закриває програму.
- **Фокус.** Панелі при відкритті шару фокус не втрачають у сенсі «активності»: активною лишається та сама панель, і після закриття шару фокус повертається в неї. Для файлу з архіву шар показується після розпакування в тимчасову папку, а заголовок показує віртуальний шлях.
- **Асинхронність.** Відкриття шару — `await OpenViewerAsync(...)`: метод завершується після закриття шару й повертає останнє переглянуте зображення (курсор панелі стає на нього).
- **Чому шар, а не вікно.** Не виникає проблем порядку вікон (діалог пароля під вікном прогресу) і стрибків фокуса між вікнами, немає зайвої кнопки на панелі завдань, переглядач змінює розмір разом із вікном і бере ті самі шрифти й кольори. Ціна: переглядач не можна перенести на інший монітор і не можна відкрити кілька одночасно.

Для тексту читається не більше 4 МБ. Кодування визначається так: BOM UTF-16, інакше наявність нульових байтів у перших 8 КБ (тоді hex-дамп перших 64 КБ), інакше суворий UTF-8 із відкатом на windows-1251.
<img width="1186" height="713" alt="зображення" src="https://github.com/user-attachments/assets/b9c5384a-f023-48e9-826a-1778e3cdfc25" />


### 6.5. Перегляд зображень

F3 на файлі з розширенням png, jpg, jpeg, jpe, jfif, gif, bmp, webp, ico або wbmp відкриває в шарі переглядач зображень замість текстового. Файл читається повністю й декодується SkiaSharp у фоновому потоці, тому інтерфейс не блокується; результат перетворюється на заморожений BitmapSource. Враховується EXIF-орієнтація фото. Для анімованого GIF показується перший кадр.

Зображення за замовчуванням вміщується у вікно (без збільшення понад 100 %). Масштаб змінюється колесом миші навколо курсора та клавішами +/−, зсув виконується перетягуванням. Клавіші ←/→ перемикають зображення поточного каталогу в порядку панелі, а після закриття курсор панелі стає на останнє переглянуте. Файл із невідомим або пошкодженим форматом дає повідомлення в самому шарі.

<img width="1466" height="911" alt="зображення" src="https://github.com/user-attachments/assets/407666d8-e967-41ef-8c33-8ad1182e8a0b" />


### 6.6. Збереження сеансу

При закритті вікна (F10, Alt+F4, кнопка закриття, завершення сеансу Windows) у `settings.json` записуються розмір і положення вікна (для розгорнутого вікна — його звичайні межі та прапорець «розгорнуте») і каталоги обох панелей. Порожній шлях означає, що панель показувала список дисків.

При запуску вікно повертається на збережене місце, але лише якщо воно ще достатньо потрапляє на екран (монітор могли відключити); інакше діють розміри за замовчуванням. Для кожної панелі береться збережений каталог, а якщо його вже немає, то найближчий існуючий батьківський; без збережених даних панель відкриває домашній каталог. Мережеві шляхи (UNC і мережеві диски) не відновлюються: перевірка недоступного ресурсу може підвісити запуск, тому панель відкриває домашній каталог.

### 6.7. ZIP як віртуальний каталог

Шлях до вмісту архіву виглядає як звичайний: `C:\папка\a.zip\внутрішній\шлях`. Розбір шляху (`ArchiveFs.TrySplit`) шукає серед його складових файл із розширенням .zip; завдяки цьому працюють ті самі навігація, Backspace, Ctrl+G, збереження шляхів і «поміняти панелі». Каталоги в архіві виводяться з імен записів, тож у них показуються навіть каталоги без власного запису. Для кожного елемента архіву в `FileItem` зберігається `EntryName` (ім'я запису через `/`).

- **Перегляд і відкриття.** F3 і Enter на файлі розпаковують його в `%TEMP%\TwinPane` (з прогресом і скасуванням) і показують у переглядачі або відкривають програмою за замовчуванням. Тимчасова папка очищається при запуску й виході. Редагування (F4) всередині архіву заборонене: правки не повернулись би в архів.
- **Розпакування (F5/F6 з архіву на диск).** Імена записів перевіряються на вихід за межі каталогу призначення: імена з `.`, `..` чи двокрапкою не розпаковуються. Файли пишуться через тимчасовий файл. При переміщенні з архіву видаляються лише повністю оброблені елементи.
- **Додавання (F5/F6 з диска в архів).** Каталоги додаються рекурсивно; посилання й junction пропускаються. Архів (або каталог, у якому він лежить) не можна додати в самого себе. Вказавши в запиті шлях до існуючого .zip, файли можна додати до нього й з панелі, яка показує звичайний каталог. Між архівами (або в межах одного) копіювання йде через тимчасову папку.
- **Видалення, перейменування, F7, Shift+F4.** Видалення з архіву незворотне (кошика немає) і вимагає підтвердження. Перейменування каталогу змінює імена всіх його записів. F7 створює запис каталогу, Shift+F4 — порожній файл.
- **Безпека змін.** Будь-яка зміна виконується над копією архіву (`*.twinpane-tmp` поруч), яка підміняє оригінал лише після успіху, тому скасування або збій не псують архів.
- **Кодування імен.** Нові записи пишуться в UTF-8. Для старих архівів без прапорця UTF-8 (cp866, cp1251) у опціях можна вибрати кодування імен; обране кодування застосовується до всього архіву, тому для сучасних архівів із UTF-8 його слід лишати на «Авто».
- **7z і RAR (лише читання).** Відкриваються так само, як ZIP, через SharpCompress: навігація, F3, Enter на файлі та копіювання (F5) в сусідню панель працюють. Переміщення, додавання, видалення, перейменування та створення в таких архівах заборонені й дають повідомлення про режим «лише читання». Кодування імен із опцій застосовується і до RAR (7z зберігає імена в Unicode). Файли з «суцільних» (solid) архівів 7z і RAR розпаковуються повільно: щоб дістати один файл, доводиться розпакувати весь блок до нього (так само працює й 7-Zip). Щоб це не скидалося на зависання, при розпаковуванні з таких архівів прогрес рахується за прочитаним обсягом самого архіву (`OpContext.SourceProgress`, `ProgressFileStream`), а скасування працює й посеред довгого розпакування, бо кожне читання архіву перевіряє токен скасування. Кілька файлів із суцільного архіву розпаковуються по одному, і кожен читає блок від початку.
- **Зашифровані архіви.** ZIP із зашифрованими записами відкривається через SharpCompress (звичайні ZIP — вбудованими засобами). Імена файлів у ZIP не шифруються, тому список видно одразу; у 7z і RAR із зашифрованими іменами пароль потрібен уже при вході в архів. Пароль запитується не винятком, а викликом `ArchivePasswords.Provider`: `ArchiveFs` сам просить пароль там, де він потрібен (при відкритті архіву або при читанні першого зашифрованого запису), а операція триває без перезапуску. Provider реєструє `MainWindow`; з фонового потоку він показує діалог через `Dispatcher.Invoke`, а власником діалогу є активне вікно (зокрема вікно прогресу). Поки діалог пароля відкритий, вікно прогресу не показується (воно спливало б поверх діалогу), а якщо воно вже видиме, воно стає власником діалогу. Відмова в діалозі — `OperationCanceledException`, тобто звичайне скасування операції. Пароль зберігається лише в пам'яті на час сеансу, для кожного архіву окремо. Неправильний пароль виявляється пробним читанням початку запису (потік `DecryptionGuardStream`); тоді запит повторюється з відповідним повідомленням. Якщо помилка розшифрування трапилась пізніше, пароль забувається, а користувач бачить звичайну помилку читання з підказкою. Зашифровані ZIP не змінюються: перезапис через .NET міг би зіпсувати зашифровані записи.
- **Обмеження ZIP.** Зашифровані ZIP можна лише читати; вміст доданого файлу .NET тримає в пам'яті до завершення запису (файли понад 2 ГБ додати не вдасться); для змін копіюється весь архів.

### 6.8. Розмір каталогів і значки файлів

- **Розмір каталогу.** F3 на каталозі рахує його розмір разом із підкаталогами (`FileOps.MeasureDirectory`; для каталогу в архіві — `ArchiveFs.MeasureDirectory`). Розрахунок йде у фоні з вікном прогресу, у якому видно проміжні підсумки, і його можна скасувати. Посилання й junction не обходяться, недоступні елементи пропускаються й показуються окремим рядком. Результат (розмір, кількість файлів і підкаталогів) показується у вікні й лишається в колонці «Розмір» замість `<DIR>`. Панель запам'ятовує підраховані розміри, поки вона оновлюється в тому самому каталозі (зміна сортування, Ctrl+R), а при переході в інший каталог чи після копіювання, переміщення або видалення вони скидаються. Сортування за розміром враховує підраховані розміри каталогів.
- **Значки файлів.** Значок для колонки «Ім'я» береться з оболонки Windows (`SHGetFileInfo`) й кешується (`IconCache`). Значок за розширенням отримується без звернення до файлу, тому не гальмує навіть на мережевих дисках; власні значки читаються з диска лише для .exe, .lnk, .ico, .scr, .cur (не для файлів усередині архівів). Для дисків використовуються стандартні значки оболонки за типом диска (фіксований, змінний, мережевий, оптичний), для каталогів і запису «..» — значок папки. Розмір значка дорівнює розміру шрифта панелі. Вимкнення в опціях прибирає значки й колонку під них.

### 6.9. Пошук файлів

Alt+F7 відкриває діалог пошуку (внутрішній, розтягнутий на все вікно; вміст — `SearchView`) з полями «Маска файлів», «Містить текст» і «Шукати в», прапорцями «З урахуванням регістру» та «Шукати в архівах (лише за іменами)» і списком результатів, що наповнюється під час пошуку. Пошук починається з каталогу активної панелі (це може бути й каталог усередині архіву); якщо панель показує список дисків, поле порожнє, а порожнє поле означає «усі фіксовані диски». Уся логіка лежить у `FileSearch.cs` і не залежить від UI.

- **Маски** (`FileMask`). Як у Far: `*` — будь-яка кількість символів, `?` — один; кілька масок розділяються комою або крапкою з комою; усе після `|` — винятки (`*.cs,*.xaml|*.g.cs`). Порожня маска та `*.*` збігаються з усіма іменами, навіть без крапки. Регістр не враховується, маска перевіряється лише для імені. За маскою перевіряються й каталоги, тож `doc*` знайде і файли, і каталоги.
- **Текст.** Якщо поле «Містить текст» заповнено, повертаються лише файли з таким текстом (каталоги — ні). Кодування визначається для кожного файлу: UTF-16 за BOM; нульові байти в перших 8 КБ означають двійковий файл, і він пропускається (UTF-16 без BOM теж вважається двійковим); інакше UTF-8, а для тексту з не-ASCII літерами додатково windows-1251. Файл читається блоками по 64 К символів із перекриттям на стику, тому слово на межі блоків не губиться, скасування діє навіть усередині великого файлу, а файли, відкриті іншими програмами, читаються без помилок.
- **Архіви.** З прапорцем «Шукати в архівах» маска перевіряється для імен записів у ZIP, 7z і RAR (зокрема для каталогів, які існують лише як частина шляху запису). Вміст записів не переглядається, тому разом із текстом прапорець не діє, і поле вимикається. Пошук ніколи не показує запит пароля: архів із зашифрованими іменами й невідомим паролем пропускається й рахується (`ArchivePasswords.NoPrompt` робить запит скасуванням); пароль, уже введений у цьому сеансі, використовується.
- **Обхід.** Ітеративний (без рекурсії), каталоги йдуть за алфавітом. Посилання й junction (ReparsePoint) не обходяться. Приховані та системні елементи пропускаються, якщо не ввімкнено їх показ (Ctrl+H, опції). Недоступні каталоги й файли пропускаються й рахуються, кількість показує рядок стану.
- **Потоки й результати.** Пошук іде в `Task.Run`; знахідки потрапляють у `ConcurrentQueue`, а таймер (≈120 мс) переносить їх у список в UI-потоці, тож тисячі знахідок не підвішують вікно. Рядок стану показує, який каталог переглядається. Esc (або кнопка «Зупинити») зупиняє пошук, повторний Esc закриває діалог; закриття діалогу під час пошуку скасовує його.
- **Перехід.** Enter, подвійний клік або «Перейти» закривають діалог, а активна панель переходить у каталог знайденого елемента (у тому числі всередині архіву) і ставить на нього курсор.
- **Збереження.** Маска й обидва прапорці зберігаються в `settings.json` (`SearchMask`, `SearchMatchCase`, `SearchInArchives`). Текст «Містить» живе лише до виходу із застосунку.

### 6.10. Зовнішній редактор

F4 і Shift+F4 відкривають файл у зовнішньому редакторі. Його задає поле «Редактор (F4)» в опціях (F9) — командний рядок `програма [аргументи]` (`AppSettings.ExternalEditor`); кнопка «…» відкриває вибір програми. Порожнє поле — Блокнот.

- **Шлях до файлу.** Замість `{file}` підставляється шлях у лапках (регістр не важливий, можна кілька разів; `"{file}"` у лапках не подвоюється). Якщо `{file}` немає, шлях дописується в кінець. Приклади: `notepad++.exe`, `code -g {file}`, `"C:\Tools\Edit.exe" /open {file}`.
- **Розбір програми** (`ExternalEditor.Build`). Програма — або в лапках, або існуючий файл (навіть зі шляхом із пробілами без лапок), або перше слово рядка. Змінні середовища (`%ProgramFiles%`) розкриваються в налаштуванні, але не в шляху до файлу.
- **Запуск.** Через оболонку (`UseShellExecute`), тож працюють і `.bat`/`.cmd`; робочий каталог — каталог файлу. Назву без шляху (`code`, `notepad++`) спершу розшукує `ProgramLocator`: системні каталоги, `PATH`, далі зареєстровані «App Paths», але не каталог файлу, тож сторонній файл, що лежить там, не запуститься. Помилку запуску показано повідомленням з назвою редактора й підказкою перевірити опції.
- **Збереження.** Значення записується в `settings.json` за «OK» (за «Скасувати» лишається попереднє). Редагувати файли всередині архівів, як і раніше, не можна.

### 6.11. Внутрішні діалоги

Діалоги показуються не окремими вікнами, а шаром `DialogLayer` усередині головного вікна: затемнений підложок на все вікно й картка в кольорах поточної схеми (шрифт той самий, що в панелях). Тому вони однакові в усіх схемах (на відміну від системного `MessageBox`, який у темній схемі лишався світлим), мають підписи кнопок мовою застосунку й не створюють окремих вікон. Для цього в шарі є власні стилі кнопок, полів вводу, прапорців, списків, що розкриваються, і індикатора прогресу — усі беруть кольори зі схеми.

- **Що внутрішнє.** Усе, крім двох системних діалогів нижче: повідомлення (`Dialogs.Message`), запитання «Так / Ні» (`Dialogs.Confirm`: видалення в кошик — Enter означає «Так», назавжди — «Ні»), запит рядка (`Dialogs.Prompt`), запит про наявний елемент (`AskOverwrite`), запит пароля до архіву, прогрес операції (`ProgressDialog`), опції (`Dialogs.Options`) довідка (`Dialogs.Help`, вміст — `HelpContent`) і пошук файлів (`Dialogs.Search`, вміст — `SearchView`). Системними лишаються вибір програми-редактора (`OpenFileDialog`) і аварійне повідомлення про необроблений виняток.
- **Два способи показати.** `Show` чекає відповіді у вкладеному циклі повідомлень (`DispatcherFrame`), як `ShowDialog`, тож `Dialogs.Prompt(...)` просто повертає значення; із фонового потоку виклик переноситься в UI-потік. `Open` лише показує діалог і повертає `DialogHandle` (заголовок, кнопки, `Close`, `Wait`): так працює прогрес, поки йде операція, а опції чекають відповіді через `Wait` і змінюють підписи під час зміни мови.
- **Стек.** Відкритих діалогів може бути кілька (`DialogStack`): запит пароля лягає над прогресом. Якщо прогрес ще не показано, а запит пароля вже відкрито, прогрес чекає (`_prompting`), щоб не накрити запит.
- **Клавіші й миша.** Esc скасовує верхній діалог, Enter натискає кнопку за замовчуванням (у полі вводу) або ту, що має фокус; Tab не виходить за межі картки. У відкритому списку `ComboBox` Esc і Enter належать списку. Діалог може мати власні клавіші (довідка: стрілки, PgUp/PgDn, Home/End прокручують, F1 закриває). Поки діалог відкрито, головне вікно не обробляє клавіш, а підложок перехоплює миша; під час операції (`_busy`) клацання по самому діалогу пропускаються, інакше не можна було б скасувати операцію чи відповісти на запит пароля.
- **Фокус завжди в діалозі.** Поки діалог відкрито, `FilePanel.FocusCurrent` нічого не робить (зокрема відкладений виклик, поставлений у чергу ще до появи діалогу: так після скасованої операції панель забирала фокус у повідомлення, і Enter відкривав файли під ним). Якщо фокус усе ж опинився поза діалогом, головне вікно повертає його (`DialogLayer.FocusTop`), передає клавішу діалогу (`ProcessKey`) і не пускає її до панелі.
- **Прогрес.** Кнопка «Скасувати» (`Closes: false`) і Esc лише просять зупинити операцію й вимикають кнопку; діалог закриває `Finish`, коли операція справді завершилась. Примусове закриття (закривається вікно) зупиняє операцію теж.
- **Опції.** Зміни (схема, шрифт, мова) видно одразу; «Скасувати» й Esc повертають усе назад, «OK» зберігає (разом із зовнішнім редактором).
- **Закриття вікна.** `OnClosing` закриває всі діалоги примусово (`CancelAll`), щоб виклики, які чекають відповіді, не зависли.
- **Пошук.** `Dialogs.Search` відкриває великий діалог (`fill`) на весь простір вікна. Enter у полях починає пошук (це кнопка за замовчуванням), Enter у списку результатів переходить до вибраного; Esc спершу зупиняє пошук, вдруге закриває діалог. Повідомлення «каталог не знайдено» виводиться в рядку стану діалогу.

### 6.12. Зовнішній термінал

F2 відкриває термінал у каталозі активної панелі (в архіві — у каталозі, де лежить архів; у списку дисків — у домашньому каталозі). Його задає поле «Термінал (F2)» в опціях — командний рядок `програма [аргументи]` (`AppSettings.ExternalTerminal`).

- **За замовчуванням.** Порожнє поле — Windows Terminal, а якщо його не встановлено — Windows PowerShell.
- **Каталог.** Робочий каталог задається завжди; `{dir}` замінюється шляхом каталогу в лапках для програм, яким потрібен аргумент. Windows Terminal не зважає на робочий каталог, тому `wt` без аргументів отримує `-d .`; із власними аргументами додайте це самі (`wt -d . -p "Command Prompt"`).
- **Пошук програми.** Як і для редактора (6.10), назву без шляху розшукує `ProgramLocator`; з каталогу панелі вона ніколи не береться.

## 7. Кольорові схеми та шрифти

- Усі кольори задаються як іменовані ресурси застосунку (DynamicResource), тому зміна схеми оновлює інтерфейс без перезапуску.
- Випадні меню (вибір диска, Alt+F1 / Alt+F2) теж малюються в кольорах схеми: `ContextMenu` і `MenuItem` мають власні стилі в `App.xaml` (пункт під курсором має кольори курсора, поточний диск позначено галочкою).
- Елементи списку фарбуються за типом: каталоги (`DirFg`), програми й скрипти .exe, .bat, .cmd (`ExecFg`, контрастний зелений), архіви zip, 7z, rar, tar, gz, tgz, bz2, xz, zst, cab та подібні (`ArchiveFg`, червоний), приховані й системні (`HiddenFg`), позначені (`MarkFg`). Перемагає конкретніший колір: прихований .exe показується як прихований, позначений архів — як позначений, а рядок із курсором завжди має кольори курсора. Результати пошуку фарбуються так само. У світлій схемі колір позначених — фіолетовий, щоб його не плутали з червоним кольором архівів.
- Вбудовані схеми: **Classic** (синя, як у NortonCommander, типова), **Світла**, **Темна** та **Як у Windows** (вибір світлої чи темної за системним параметром).
- Шрифт і розмір задаються на головному вікні й успадковуються всіма елементами. Після зміни панелі перераховують ширину колонок у «символах» вибраного шрифта.
- Селектор (курсор) показується лише в активній панелі, у неактивній вибраний рядок не підсвічується; активну панель додатково виділяє рамка.
- Колонка розміру вирівнюється пробілами, тому за замовчуванням у списку лише моноширинні шрифти (визначаються порівнянням ширини літер «i» та «W»).
- Смуги прокрутки мають власний шаблон, що бере кольори зі схеми.
- Діалог опцій застосовує зміни одразу; «Скасувати» повертає попередні значення, «OK» зберігає.

## 8. Обробка помилок і безпека

- Недоступні каталоги та файли дають повідомлення, а не аварійне завершення; панель лишається на попередньому місці.
- Помилки файлових операцій накопичуються й показуються разом (не більше десяти рядків).
- Несподівані винятки у фонових командах і в UI-потоці перехоплюються й показуються повідомленням, а не завершують застосунок.
- Видалення за замовчуванням оборотне (кошик); незворотне видалення потребує окремої комбінації (Shift) і підтвердження.
- Відкриття файлів іде через оболонку Windows (ShellExecute), тому поведінка збігається з Провідником.
- Застосунок не вимагає прав адміністратора і не виконує мережевих запитів.
- Паролі архівів зберігаються лише в пам'яті на час сеансу, на диск (зокрема в settings.json) не записуються.

## 9. Продуктивність

- Список використовує віртуалізацію ListView, тому великі каталоги не створюють тисячі візуальних елементів.
- Каталог читається синхронно в UI-потоці. Для дуже великих каталогів і мережевих дисків це може викликати короткі «завмирання». %%(TODO:Перейти на асинхронне зчитування з поступовим заповненням списку)%%
- Копіювання йде файл за файлом шматками по 1 МБ із перевіркою скасування між шматками.
