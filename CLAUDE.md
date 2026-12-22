# ProtoSim

## Keep the two UIs identical

ProtoSim has two user interfaces that must look and work the same:

- **Desktop app**: `src/ProtoSim.App` (Avalonia, Fluent theme, Inter font). Layout lives in `MainWindow.axaml`, `Views/*.axaml` and `Themes/AppStyles.axaml`.
- **Web UI**: `src/ProtoSim.Server/Web` (plain ES modules served by `protosim-server`). Layout lives in `index.html`, `app.js` (main window), `nav.js` (endpoint panels), `device.js`, `client.js`, `logic.js`, `logview.js` and `app.css`.

Rules for every change:

1. **Any UI change is made in both UIs, the same way, in the same pull request.** That covers menus and menu items, buttons, labels and tooltips, tabs, grid columns, dialogs and their wording, colours, spacing, keyboard shortcuts and behaviour.
2. Wording is copied exactly. If the desktop says "Clear all tags…", the web UI says "Clear all tags…".
3. The web UI maps desktop controls like this: `DataGrid` → `grid.js` (`dataGrid`), `PropertyGrid` → `forms.js` (`propertyGrid`), `LogView` → `logview.js`, `MessageDialog`/`TextPromptDialog` → `dialog`/`confirmBox`/`promptBox` in `ui.js`, menus and flyouts → `menuBar`/`openMenu`/`dropButton` in `ui.js`, theme brushes in `App.axaml` → CSS variables at the top of `app.css`.
4. Large lists in the web UI must stay virtualised (`dataGrid` only renders the rows in view). Don't build one DOM element per tag for a whole device: that is what made page switching slow before.
5. Only features the server cannot offer may differ (for example the desktop's Exit, Connect to server and View > Log viewer, which have no meaning in a browser). Note any such difference in a comment next to the code.
6. Check both: run the desktop app and the server (`dotnet run --project src/ProtoSim.Server -- run`), open both on the same page and compare them side by side, in light and dark theme.
7. Labels use Title Case: menu items, buttons, tabs, column headers, check boxes, dialog titles and setting names ("Remote Endpoints", "Fault Injection", "Move Local Endpoint to Group", "Save As…"). Short words (a, an, the, and, or, to, of, in, on, as, for, by, from, with) stay lower case unless they come first or last. Tooltips and sentences stay in sentence case.

## Help

Every feature that is added or changed is described in the help (`src/ProtoSim.App/Help/index.html`, which both UIs show). Keep it thorough but concise, and make sure nothing runs outside its card (long code wraps, wide tables sit in a `.table-wrap`). Screenshots are live pictures of the web UI taken by `tools/help/capture.js` from `tools/help/demo-project.psim`, which only uses generic names; never put a customer's endpoints, tags or host names in the help. Add a picture as `<img data-shot="name">` plus an entry in the script's `SHOTS`, then run the script against a scratch server (see the comment at its top).
