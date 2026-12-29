> **Community-fixed build of AITool.** Based on
  > [VorlonCD/bi-aidetection](https://github.com/VorlonCD/bi-aidetection),
  > with fixes for: crop errors in Prediction Object Detail, static mask
  > messages, settings saved safely on exit, settings file size (removes
  > duplicate object entries, about 90% smaller), masks kept inside the
  > image, correct camera names in the log, corrected statistics and
  > mask-matching calculations, DeepStack tab hidden when DeepStack isn't
  > installed, a fix for settings saves clashing, number plates no longer
  > dropped as "too small", History picture always fits the window,
  > History list no longer freezes, option to always use a refinement
  > server on chosen cameras (e.g. plates at night), option to skip
  > already-masked objects (e.g. parked cars) on a refinement server,
  > duplicate entries removed from the relevant objects lists, day/night
  > versions of the same object (e.g. Person by day and by night), "No face
  > found" no longer treated as a server error, History no longer leaves
  > an old mask on screen, Stats graphs can be reset and no longer freeze
  > the window, object size stats can be reset, History images can be
  > marked as wrongly relevant, the time each smallest size was seen,
  > object size stats not skewed by masked objects, YOLOv8 custom models
  > loaded on each server, files and links open properly, a sortable
  > Size column in History, whole-word People/Vehicle/Animal filters,
  > the pictures behind each object's largest and smallest size kept,
  > unknown objects (e.g. 'Tv') kept out of History if you choose,
  > refinement server "0 of 1 available" fix, Min % can't be set above
  > Max % (and bad values are repaired), masks for one object only (and
  > one for all vehicles) in Custom Masking, History filters by vehicle,
  > person and animal type, single wrong objects can be marked in a
  > picture with more than one, updated ImageSharp and SQLite.
  > Downloads: see **Releases**. All credit for AITool to VorlonCD.
>
>
>
# AI Detection for Blue Iris
Alarm system for Blue Iris based on Artificial Intellience. Can send alerts to Telegram.

This is the Tinbum1 fork of the  awesome VorlonCD fork of gentlepumpkins AITool project.   

Changes are listed in the commit history (hit ... for each to expand):
https://github.com/Tinbum1/bi-aidetection/commits/master
https://github.com/VorlonCD/bi-aidetection/commits/master

### Download
https://github.com/Tinbum1/bi-aidetection/tree/master/src/UI/Installer

### Install guide and discussion
https://ipcamtalk.com/threads/tool-tutorial-free-ai-person-detection-for-blue-iris.37330/

* [MQTT Configuration Guide](mqtt.md)

### Key Features
- analyze Blue Iris motion alerts using Artificial Intelligence and sort out false alerts
- detect humans and selected objects
- send alert images to Telegram using a bot (optional)
- one alert image per event
- statistics and individual configuration for every camera

### Screenshot
![Screenshot](https://ipcamtalk.com/attachments/processing1-53-png.44807/)

### How to contribute
1. install Visual Studio
2. download project as .zip and unpack somewhere
3. go to ./src/ and open bi-aidetection.sln with Visual Studio.

Using the Github extension for Visual Studio:
1. install Visual Studio
1. install Github Extension from here https://visualstudio.github.com/
2. Click the green button "clone or download" above this text
3. Select "Open in Visual Studio"
