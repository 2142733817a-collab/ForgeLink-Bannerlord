# Native menu crash on 2026-11-20

- ForgeLink 0.5.0 was withdrawn and the installed module restored to 0.4.0.
- Windows reported access violation 0xc0000005 in `Qt5Widgets.dll` at RVA `0x171924`. The dump shows a null `this` pointer in `QMenuBar::cornerWidget`, reached from `QMainWindow::setMenuBar` and `QMainWindow::menuBar`. The first 0.5.0 menu implementation called `menuBar()` during editor ticks; its creation log had not been reached.
- The editor uses an existing custom menu widget. `QMainWindow::menuBar()` tries to create or replace it and can crash in this configuration. The independent test used a plain empty main window, so it did not model the failure.
- The development fix (0.5.1) only reads `menuWidget()` and searches its existing QObject descendants for a unique `QMenuBar`. It leaves an absent or ambiguous menu unchanged. A separate-process Qt fixture now tests absent, standard, and nested custom menu widgets, click handling and removal.
- This fixture is not the Bannerlord editor: 0.5.1 must remain uninstalled and unreleased until the actual editor lifecycle and menu are verified in an isolated test using a disposable scene.
