AITool scripts
==============

These PowerShell scripts come with AITool and are installed in its
Scripts folder (e.g. C:\AI Tool\Scripts). Run from there, they find that
AITool's settings by themselves.

- AITool-size-limits.ps1: the size report. Shows how big each object has
  been seen, per camera, next to its Min % / Max % limits, and offers to
  fix limits that are blocking real detections.
- AITool-set-alert-confidence.ps1: sets the minimum confidence of every
  object in every camera's Telegram, MQTT and Pushover lists (25% unless
  you say otherwise). On its own it only shows what would change; add
  -Apply, with AITool closed, to change it.
- AITool-alert-restrictions.ps1: the alert report. Shows, per camera,
  which Telegram, MQTT and Pushover object settings actually stop or
  restrict alerts compared with the camera's main relevant objects list.
  It only reads the settings, and opens a coloured report in your browser.

Each has a HOW-TO next to it. To run one, in PowerShell:

    powershell -ExecutionPolicy Bypass -File "C:\AI Tool\Scripts\AITool-size-limits.ps1"

In AITool they're also under "Scripts": the button next to "Updates"
(bottom of the Settings tab), History's right-click menu, and the tray
icon's menu when AITool is minimised to the tray.

The installer can also put desktop shortcuts to them (tick "Desktop
shortcuts for the AITool scripts").

Neither script prints any keys or passwords from the settings file.
