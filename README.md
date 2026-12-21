# FlaUInspect

![FlaUInspect](src/FlaUInspect/FlaUInspect.png)

## Custom build releases

**Latest: [v1.0.8](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/tag/v1.0.8)**, [download zip](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/download/v1.0.8/FlaUInspect-v1.0.8-win-x64.zip)

Unzip and run `FlaUInspect.exe`. It is a self-contained win-x64 build, so no .NET install is needed. [All releases](https://github.com/ndquang0208/FalUi-Inspect-custom/releases) (the [latest release](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/latest) link always opens the newest one).

| Version | Date | Main changes | Download |
|---|---|---|---|
| [v1.0.8](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/tag/v1.0.8) | 2026-12-21 | Window tab adds **Export MD** to save the captured tree, locators, warnings and WIN+D details as a Markdown (`.md`) file | [zip](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/download/v1.0.8/FlaUInspect-v1.0.8-win-x64.zip) |
| [v1.0.7](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/tag/v1.0.7) | 2026-12-18 | Window capture (WIN / WIN+D) shows the element tree, has a Copy Tree button and a `Path` line on every card; each XPath matches exactly one element | [zip](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/download/v1.0.7/FlaUInspect-v1.0.7-win-x64.zip) |
| [v1.0.6](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/tag/v1.0.6) | 2026-12-02 | Ctrl+hover always works; hovering elements of another process; clipboard, settings and hung-app fixes | [zip](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/download/v1.0.6/FlaUInspect-v1.0.6-win-x64.zip) |
| [v1.0.5](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/tag/v1.0.5) | 2026-11-19 | Ctrl+hover selects the exact control under the mouse; hover uses the chosen UIA2/UIA3 | [zip](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/download/v1.0.5/FlaUInspect-v1.0.5-win-x64.zip) |
| [v1.0.4](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/tag/v1.0.4) | 2026-11-19 | Highlights are cleared when the target app closes; Refresh after the app exits; fewer crashes | [zip](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/download/v1.0.4/FlaUInspect-v1.0.4-win-x64.zip) |
| [v1.0.3](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/tag/v1.0.3) | 2026-11-11 | Select is an independent toggle; `log.txt` for crashes and freezes | [zip](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/download/v1.0.3/FlaUInspect-v1.0.3-win-x64.zip) |
| [v1.0.2](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/tag/v1.0.2) | 2026-10-29 | Hover and AUTO can select popups, drop-downs and dialogs; TOP stays on top | [zip](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/download/v1.0.2/FlaUInspect-v1.0.2-win-x64.zip) |
| [v1.0.1](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/tag/v1.0.1) | 2026-10-28 | WIN+D capture with Details; HelpText on every step; search match navigation | [zip](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/download/v1.0.1/FlaUInspect-v1.0.1-win-x64.zip) |
| [v1.0.0](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/tag/v1.0.0) | 2026-06-05 | First build: REC / AUTO / WIN recording, tree search, TOP | [exe](https://github.com/ndquang0208/FalUi-Inspect-custom/releases/download/v1.0.0/FlaUInspect.exe) |

The sections below come from the upstream [FlaUInspect](https://github.com/FlaUI/FlaUInspect) project.

## NEW 3.0.0

New version released! Download it [here](https://github.com/FlaUI/FlaUInspect/releases/tag/v3.0.0)

This is a major update with a lot of changes:
- using separated window for process
- new UI
- Dark and Light theme support
- implement settings
- new icons
- new application selection bounding 
- redesigned:
  - property grid
  - control tree
  - menu buttons
  - mouse hover control selection
- improved performance
- fixed and redesigned 3-state highlight of selected control

#### Screenshot of new UI:

Main window and selection application highlights.

<img width="600" alt="Image" src="https://github.com/user-attachments/assets/f0a23f20-f994-4a17-b83b-3da6c96e337f" />

Main window display application and allow user to select it from list or press and hold Find window button and drag mouse over applications. The FlaUinspect will highlight the application under mouse cursor and select id in the list.

Hover mode

<img width="600" alt="Image" src="https://github.com/user-attachments/assets/53fbcd61-cd93-4f09-9962-13be900f4c95" />

Select Hover mode button and hold Ctrl key and move mouse over application windows. The FlaUInspect will highlight the control under mouse cursor and select it in the tree.

Highlight selection

<img width="600" alt="Image" src="https://github.com/user-attachments/assets/7e5c8767-e75f-449b-adb5-cbd55522f405" />

Select Selection Mode button and click on any control in the application. The FlaUInspect will highlight the selected control in the application.

Highlight selectin and Dark theme

<img width="600" alt="Image" src="https://github.com/user-attachments/assets/7b9db566-6e3b-459d-bc49-1715a172a189" />

FlaUinspect supports Light and Dark theme currently.

### 2.0.0

Download it [here](https://github.com/FlaUI/FlaUInspect/releases/tag/v2.0.0)

This is a major update with a lot of changes:

* Complete rewrite of the application
* New UI
* New features
* Much more stable
* Based on .NET 8
* Three separate versions for UIA2 and UIA3 and default with choosing on startup

### Installation

To install FlaUInspect, either build it yourself or get the zip from the releases page here on
GitHub (https://github.com/FlaUI/FlaUInspect/releases).

### Description

There are various tools around which help inspecting application that should be ui tested or automated. Some of them
are:

* VisualUIAVerify
* Inspect
* UISpy
* and probably others
  Most of them are old and sometimes not very stable and (if open source), a code mess to maintain.

FlaUInspect is supposed to be a modern alternative, based on [FlaUI](https://github.com/Roemer/FlaUI).

On startup of FlaUInspect, you can choose if you want to use UIA2 or UIA3 (
see [FAQ](https://github.com/Roemer/FlaUI/wiki/FAQ) why you can't use both at the same time).
You can use pre-built versions of FlaUInspect.UIA2 and FlaUInspect.UIA3 if you want to use a version of UIA.

###### Main Screen

![Main Screen](https://github.com/user-attachments/assets/6212341b-9776-4907-9edc-acc00073c92e)

##### Tool buttons

| Buttons        | Description                                                                                               |
|----------------|-----------------------------------------------------------------------------------------------------------|
| Hover Mode     | Enable this mode to select the item the mouse is over immediately in FlaUInspect when control is pressed  |
| Selection Mode | Selected item in tree will highlight on screen                                                            |
| Focus Tracking | Enable this mode that the focused element is always automatically selected in FlaUInspect                 |
| Show XPath     | Enable this option to show a simple XPath to the current selected element in the StatusBar of FlaUInspect |

### Release Notes 2.0.0

* Deployed FlaUInspect, FlaUInspect.UIA2, and FlaUInspect.UIA3 applications with hardcoded UI2 or UI3 selection.
* Refactored code and implemented asynchronous operations.
* Redesigned the property grid; collapsed groups remain collapsed after selecting another control.
* Added a third selection state: highlighting the selected control in an application.
* Included a refresh button for each item in the tree.
  *Refined icons.

