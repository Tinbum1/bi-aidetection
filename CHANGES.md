# AITool, with fixes and updates

This is [VorlonCD/bi-aidetection](https://github.com/VorlonCD/bi-aidetection) (AITool) with fixes and updates. Downloads are on the [Releases](../../releases) page: the installer (with .NET included) or a zip.

## Latest changes

- **Help: colours explained:** a new "Colours at a glance" section says what every colour means: boxes on pictures, History, cameras, Relevant Objects, AI servers, Prediction Details, Dynamic Mask Detail (static and dynamic masks), the Log and the phone page. It also corrects which colour a relevant box is (red by default, not green).
- **Phone page tidy-up (patch 46):** the filters' Apply button is blue so it stands out, Firefox no longer shows a useless scroll bar when viewing a picture, Apply can always be reached on a short window, and the Vehicles filter (phone and History tab) has "Vehicle" for ipcam-general.
- **Only the notification services you use (patch 47):** Telegram, Pushover and MQTT only show on the camera screens once they're set up; MQTT's server is now on the Settings page; each service can use "Same objects as the camera" instead of its own list; and unused lists aren't saved, so the settings file is smaller.
- **Objects servers find, part 2 (patch 48):** objects a server returns (e.g. Amazon, FedEx, UPS from a delivery model running on the CodeProject.AI server) are remembered and no longer hidden; each AI server has an "Also finds" box for objects it hasn't returned yet; and Relevant Objects has Remove... to permanently remove objects no AI server can find, from one list or every camera's lists. Also: Add Defaults lines up with the other buttons, and the hidden and Remove buttons no longer disappear off a narrow window. And each camera's "last picture" copy no longer fails with "being used by another process", and is refreshed hourly for every camera. Camera Actions fills the window when maximised, and small option windows have a fixed size.

## All changes

Each numbered change is one patch to the original code, oldest first.

### Patch 1: Crop fix

Stops the error "Crop rectangle should be smaller than the source
bounds" when looking at detections.


### Patch 2: Mask message

When you create a static mask (Prediction Details > right-click >
Create Static Masks), a window now opens saying whether it worked
for each object, and if not, why and what to do. It's also written
to the log.


### Patch 3: Shutdown save

When you close AITool it now waits for your settings to finish
saving, so the settings file can't be left half-written.
Also: the first time you close AITool it asks "Confirm closing AI
Tool every time?", and there was nowhere to change the answer
afterwards. The Settings tab now has "Ask before closing AITool"
next to "Minimize to Tray" to turn the question on or off. The tick
boxes in "Misc Settings" and "Send Errors" are evenly spaced and
line up.
Also: on the Cameras tab, Save only saves the camera that's shown,
and picking another camera threw away unsaved changes without a
word. Now Save says "Save *" when there are unsaved changes, "Undo
changes" (next to it) puts the camera's saved settings back, and
picking another camera, leaving the tab or closing AITool asks
"Save the changes?" (Yes / No / Cancel; when AITool is closing for
an update, just Yes / No).
Also: in the camera list, the arrow keys (and Home, End, Page Up,
Page Down) could leave it on the same camera. They now move to the
next camera, asking about unsaved changes as above.
Also: with the logging level at Info (the usual), the log didn't say
what happened to each picture. Now it writes one line per picture
with its result, e.g. "Picture: RearWorkshop.20261230_164130389.
RearWorkshop.jpg: Car (84%) - Relevant (850 ms)". It can be turned
off in Other settings (patch 38).

### Patch 4: Settings size

Removes hundreds of duplicate entries that had built up in the
settings, making the settings file about 95% smaller and saving much
faster. Saving is also made crash-proof.


### Patch 5: Masks and log

Masks are kept inside the picture, a mix-up of image width/height is
fixed, and the log no longer shows the wrong camera name next to
some errors.


### Patch 6: Updates

Updates the image library AITool uses (security fixes).


### Patch 7: Mask list clean

Finishes the job of patch 4: the dynamic-mask object lists are now
cleaned of duplicates too (they were most of what was left: about 8
MB of 12 MB).


### Patch 8: Calculations

Fixes several sums: the images-per-minute figure (drifted lower
every day AITool ran, and missed images that didn't wait in the
queue), history items per minute, object size % for boxes past the
image edge, and the overlap % used to match masks (wrong for boxes
of different shapes).


### Patch 9: DeepStack tab

Hides the DeepStack tab when the old (discontinued) DeepStack
Windows app isn't installed. If it IS installed, the tab stays.
DeepStack-TYPE AI servers (CodeProject.AI, NCS2...) keep working as
before.


### Patch 10: Save clash

Stops two settings saves that happen at the same moment from
clashing ("...JSON.tmp is being used by another process" in the log,
followed by "reverting to backup copy"). Fixes a gap left by patch
4. Also retries a save that fails with "Collection was modified",
which happens when a save runs while an image is being checked
against a camera's masks.


### Patch 11: Plate size

License plates are no longer thrown out by the camera's MINIMUM size
limits ("TooSmallPercent" in the log). A plate is only about 0.5% of
the picture, so with a camera Min % of 1 every plate was dropped
even though the plate reader had read it. Maximum limits and
everything else still apply to plates.


### Patch 12: History picture

The History tab picture always fits its space. Before, making the
AITool window smaller could leave part of the picture cut off at the
side.


### Patch 13: History refresh

Stops the History list sometimes freezing (new detections no longer
appearing, filters doing nothing) until AITool is restarted. One
failed list update used to leave it stuck; now any error is logged
and the next refresh carries on.


### Patch 14: Always refine

Adds a box to Edit AI Server, under "Use as Refinement Server".
Cameras you type there ALWAYS use that server, even if nothing was
detected first. Made for reading number plates at night, when only
the plate and headlights show and no car is found. The box starts
empty, and while it's empty nothing changes.


### Patch 15: Skip masked

Adds a tickbox to Edit AI Server, under "Use as Refinement Server":
"Skip objects that are already masked". When ticked, that server
isn't asked about detections that match an existing dynamic or
static mask, such as a parked car, so it isn't kept busy re-reading
the same plate. New objects are still sent, and the mask history is
counted exactly as before. Unticked (the default), nothing changes.


### Patch 16: Object lists

Two fixes to the relevant objects lists:
- They no longer fill up with duplicates (some had four or five
  "Person" entries). Existing duplicates (same name AND same active
  times) are tidied up on the next start, keeping the entry AITool
  was using.
- The same object can be listed more than once with DIFFERENT times,
  e.g. "Person" sunrise-sunset at 62% and "Person" sunset-sunrise at
  50%. AITool now uses the entry whose time covers NOW. Before, it
  always used the first one, even outside its times.


### Patch 17: Nothing found

The face server answers "No face found in image" as a FAILURE.
AITool counted that as the server erroring and rested it for 30
seconds, so the next images with a person waited 30 seconds and
logged "REFINEMENT AI Server timed out, but only '0' of '1'
available". "No face/plates/objects found" now counts as a normal
"found nothing" result.


### Patch 18: History mask

When nothing is selected in the History list (e.g. after changing a
filter), the previous image's yellow mask no longer stays on screen
by itself.


### Patch 19: Stats graphs

The Stats tab's Timeline and Confidence graphs:
- "Reset Stats" now restarts the graphs too (they count history from
  the reset onwards; nothing is deleted).
- A camera shows only its OWN history ("Gate" no longer includes
  "Gate-Close", "Gate-Night"...).
- History is read in the background and at most every 10 seconds, so
  the window no longer shows "Not Responding" while the Stats tab is
  open.
- Both graphs describe their axes, in the same font.


### Patch 20: Size stats

AITool records the smallest, average and largest size of each object
on each camera. Adds two buttons to the relevant objects window
(next to Reset and Add Defaults): "Reset Size Stats" clears them for
that list, "Reset Size Stats (All Cameras)" for every list on every
camera. Limits and other settings are not changed. Also fixes the
average reading too low after a restart.


### Patch 21: Wrongly relevant

Right-click a History image > "Mark as Wrongly Relevant" (or
Unmark). Marked images are shown struck through in orange; History
Filters can hide them or show only them. They count as false alerts
in the Stats graphs and are left out of the size figures (those
objects' sizes are rebuilt from History without them). Each one is
listed in MarkedFalseAlerts.csv in the _Settings folder.


### Patch 22: Min seen time

Records WHEN each object's smallest size was seen (the largest
already had a time), so it can be looked up in History. Used by the
size report script.


### Patch 23: Sizes not masked

Object sizes (smallest, average, largest) are only recorded for
detections that are NOT masked. Before, a masked object such as a
parked car still counted, because sizes were recorded before the
masks were checked. A masked object can never alert, so its size
shouldn't affect the limits you set. The History rebuild (patch 21)
leaves masked detections out too.


### Patch 24: Load custom models

CodeProject.AI's YOLOv8 module starts with an empty list of custom
models (such as the license-plate model the plate reader uses). It
only fills that list when something asks for it at
/v1/vision/custom/list. Blue Iris asks when it starts, but AITool
never did, so after CodeProject.AI restarted, custom models weren't
found until something else asked. AITool now asks each
CodeProject.AI server for the list: before the first image it sends
there, every 10 minutes after that (in case CodeProject.AI has
restarted), and straight away if the last request to that server
failed (at most once every 30 seconds). It's a tiny request, and
each one is noted in the log as "Asked ... for its custom model
list" (at Debug level).
If a picture still gets "No custom models found" (it arrived in the
seconds just after CodeProject.AI restarted), AITool asks for the
list straight away and sends that picture once more, so it isn't
lost. Several pictures arriving at once share one request. This is
logged at Info level, as "Trying this image again" and "worked on
the second try".


### Patch 25: Open files and links

Right-clicking an image in History and choosing "View Image" crashed
AITool ("...is not a valid application for this OS platform"). On
.NET 8, opening a file needs an extra setting the old code didn't
have, so Windows tried to RUN the picture as a program. Fixed there
and in every other place AITool opens a file or a web link (the log
file, the errors list, help and update links). If the picture has
since been deleted, it now says so instead of crashing.


### Patch 26: History size column

Adds a "Size" column to History, straight after Detections. It
shows how big each object was as a % of the picture, largest first
(e.g. "98.87% Car, 1.3% Person"): the same % that the camera's
Min/Max size limits and the size report use. Click the column
heading to sort by the largest size, e.g. to find the one the size
report mentions. Older entries that don't record the picture size
show nothing. Adding a column resets the History column widths and
order once.


### Patch 27: History filter words

The History filters "Only People", "Only Vehicles" and "Only
Animals" looked for words anywhere in the Detections text, so
"irrelevant" counted as a vehicle (it contains "van"), and "carrot"
as a car. They now match whole words only, and this also corrects
rows already in History.


### Patch 28: Keep size records

The size report's largest and smallest sizes go back a long way,
but History is cleaned out, so the picture behind a figure could be
gone, and a false one could never be marked as wrongly relevant.
AITool now remembers which picture set each object's largest and
smallest size, keeps a copy of it in _Settings\SizeRecords, and
never cleans that History entry out while it holds the record (if
the original picture is deleted, the entry uses the copy). When a
bigger or smaller one replaces it, the copy is deleted at the next
History clean. For records from before this patch, AITool looks for
the picture in History and keeps it if it's still there.
Also fixes History's regular clean-up, which never ran: it was
meant to run every 24 hours (HistoryHoursBetweenCleaning) but only
ran when AITool started.


### Patch 29: Skip unknown objects

Adds "Store Unknown Objects" to the History Settings menu (ticked
by default). Untick it and pictures where every object found isn't
in that camera's object list (e.g. only a whole-picture "Tv") are
no longer stored in History. A picture with a Tv and a Car is still
stored, and so is anything that alerted. Pictures already in
History stay until they're cleaned out as normal.


### Patch 30: Refinement race fix

Fixes "URL request for REFINEMENT AI Server timed out, but only '0'
of '1' available" while the refinement server was actually idle.
Whether a refinement server could be used for a picture was kept in
one flag on the server, shared by every picture: when another
picture looked for a refinement server at the same moment, it reset
the flag, and this picture waited the full 30 seconds and then went
without. Each picture now keeps its own list. Also, refinement could
be skipped without a word if another picture was counting the
servers at that moment; that's fixed too.


### Patch 31: Min/Max check

A Max lower than its Min could be saved (e.g. an object's size Max
5% with Min 10%), and then that object could never trigger. Now:
- In Relevant Objects, if Max is lower than Min (confidence or size
  %), the change isn't saved: the previous values are put back and
  a message says why. To raise both, change Max first; to lower
  both, change Min first.
- In the camera's prediction limits window, Save says what to
  correct and stays open (for width, height and size, a Max of 0
  still means "no limit" there).
- Settings that are already the wrong way round are repaired when
  AITool starts (confidence Max set to 100%, size Min/Max swapped).
  A window then lists each one (camera, list and object, and what
  was changed), and it's also written to the log.


### Patch 32: Object masks

Each camera's image mask applies to every object (apart from any
set to "Object Ignores Image Mask"). Now each object can also have
its own mask, which masks only that object: e.g. the road for "Car"
(parked and passing cars ignored) while people on the road still
alert, or a hedge that blows about for "Person" only.
In the mask editor (Cameras > Edit image mask), choose "Mask for:"
at the top: "Everything (normal mask)" or "<object> only". Paint and
save each one as usual. The list shows which objects have a mask.
An object's own mask applies even if that object ignores the normal
mask. Object masks are saved next to the normal mask, e.g.
Gate_1920x1080.obj-car.bmp. (History's picture only shows the
normal mask.)
The mask editor can also take mask away, a bit at a time: tick
"Erase" (next to Brush and Rectangle), or just drag with the RIGHT
mouse button. The brush then rubs out where it goes (shown in red
while you drag), and a rectangle clears the box you draw (red
outline). Clear still empties the whole mask.


### Patch 33: Type filters

In History Filters, "Only People", "Only Animals" and "Only
Vehicles" become one choice each, with a type:
- People: Off, Any, Person or Face.
- Animals: Off, Any, Dog, Cat, Bird, Fox, Deer, Rabbit, Squirrel,
  Hedgehog, Badger, Horse, Sheep, Cow or Pig.
- Vehicles: Off, Any, Car, Truck, Bus, Van, Motorcycle, Bicycle,
  Boat, Train or Airplane. ("Truck" includes pickup trucks,
  "Motorcycle" motorbikes.)
Off = not filtering, Any = any of that kind. The menu shows the
choice (e.g. "Vehicles: Car") and is ticked when it's on.
Also fixes "Only Masked", "Hide Marked Wrongly Relevant" and "Only
Marked Wrongly Relevant", which did nothing if they were the only
filter ticked.
Also: a "Day and Time" button, with a calendar icon, on the History toolbar (between
History Filters and History Settings) shows only pictures from a
day (today, yesterday, the last 7 days, or from one date to another)
and/or a time of day (e.g. 22:00 to 06:00, across midnight). While
it's filtering, the button is pressed in and says what it shows
(e.g. "Day and Time: Today, 22:00 to 06:00"). Clear turns it off.

### Patch 34: Mark single objects

When a picture has more than one relevant object and only one is
wrong (e.g. a real Person and a wrong Car), "Mark as Wrongly
Relevant" in History's right-click menu becomes a sub-menu: "Whole
picture", or one entry per relevant object, with its confidence,
size and where it is in the picture (e.g. "Car 65%, 2.31% of
picture, bottom left"). Click an object to mark it; click it again
to unmark it. Then:
- The picture still counts as a real alert.
- Only the marked object is left out of the size stats (and so out
  of the size limits report).
- MarkedFalseAlerts.csv lists just that object.
- The row shows orange in italics (a whole marked picture is orange
  and crossed out). "Only Marked Wrongly Relevant" shows it;
  "Hide Marked Wrongly Relevant" still only hides whole pictures.
Marking every relevant object is the same as marking the whole
picture. The sub-menu only appears when one picture is selected;
with several selected, the menu marks whole pictures as before.


### Patch 35: Installer

Only matters if you want a setup .exe (e.g. for people downloading
your version from GitHub). The installer script that comes with
AITool packed an old Debug build and checked for .NET 8 only. Now
src\AITool.Setup\BUILD.bat makes AIToolSetup.<version>.exe
from the Release build, for whichever .NET (8 or 10) UI.csproj uses,
and checks for the matching .NET Desktop Runtime when installing.
The installer is saved in src\AITool.Setup\Output (ignored by git).
The GitHub build makes its installer from the self-contained build
instead, with .NET included, so it doesn't need the .NET Desktop
Runtime on the PC (add /DSELFCONTAINED to ISCC to do the same).
(Ignore src\UI\Installer\AIToolSetup.2.6.95.exe: that's the
original, unpatched 2024 installer.)
It keeps your _Settings folder, and installs into the folder AITool
last ran from.
Also: with the self-contained installer, the Select... buttons for the
input folder (Settings tab and Cameras tab) failed with "Could not
load file or assembly 'PresentationFramework'": their folder picker
needed WPF, which isn't included. They now use Windows Forms' own
folder picker (the same Windows "Select folder" window).
And the Log's "Path does not exist" message for a picture folder now
says where that folder is set: the Settings tab's Default Input Path
and/or the cameras whose own input folder it is.

### Patch 36: Check for updates

Help > Check for updates looked at VorlonCD's original AITool, so it
offered the unpatched 2.6.95 installer (which would remove all these
fixes) and said nothing about new patched versions. Now it looks at
the patched version's GitHub releases (Tinbum1/bi-aidetection):
- "Latest release" shows the newest release, and "Download"
  saves its installer to your Downloads folder. A message (always
  in front) then offers: OK closes AITool and runs the installer;
  Cancel keeps AITool running and shows the installer in your
  Downloads folder.
- Next to Check it says "You're running the latest version" (in
  green), or "A newer version is available (3.3.25). Click Download."
  (in orange), going by the version in the release's installer name.
- Release Notes lists the patched releases, and any changes not
  released yet.
- "Original (VorlonCD)" still shows his latest release (or "Link"
  if it can't be checked), as a link only: there's no Install
  button for it any more.
- "Report Issue" and "AITool on GitHub" go to the patched
  repository. Donate still goes to VorlonCD.
If the patched version moves, change "UpdateCheckGitHubRepo" in the
settings file (owner/repo).

### Patch 37: Version 3

The version number was stuck at 2.6.95 (VorlonCD raised it with a
Visual Studio add-on). Now it's 3.0: builds on your PC are 3.0.0,
and each GitHub build stamps its build number in, e.g. 3.0.42, so
each release and its installer (AIToolSetup.3.0.42.exe) has its own
number. A release tagged e.g. v3.1 is numbered 3.1.<build number>.
AITool keeps some things in the registry under its version number
(a backup of the settings, the folder it last ran from, window
positions). The first time 3.0 runs it copies them from 2.6, so
nothing is lost. The installer also finds the folder AITool last ran
from under the old version number.


### Patch 38: Scripts

The size report (AITool-size-limits.ps1), the alert confidence
script (AITool-set-alert-confidence.ps1) and the alert report
(AITool-alert-restrictions.ps1) become part of AITool, in a new
src\UI\Scripts folder with their HOW-TOs. Each build copies them
into the program's Scripts folder, so installing AITool (the
Copy-Item in step 8, the installer or a zip) puts them in
C:\AI Tool\Scripts, and they're on GitHub with the rest.
Run from there, they find that AITool's settings by themselves.
In AITool they're also under "Scripts": a button next to "Updates"
(bottom of the Settings tab), History's right-click menu, and the tray
icon's menu (when AITool is minimised to the tray). Each opens in its
own PowerShell window.
(The size report only changes limits with AITool closed, so from
there answer N to its questions, or close AITool when it asks.)
The installer can also make desktop shortcuts to them: tick
"Desktop shortcuts for the AITool scripts".
Also: an "Other settings" button there, for settings that were only
in the settings file: how many days History is kept, your location
for dusk and dawn (with a warning if it's still the default, the
middle of the USA), a tick sound when a picture arrives, the text
size (after restarting AITool), whether the log has a line for
each picture, and the settings file: "Export..." saves a copy of all
the settings to a file you choose, and "Import..." replaces them
with such a file and restarts AITool (keeping the current settings
as a backup first). AITool now also keeps a copy of its settings
each week (the last 8) in a backup folder: _Settings\Backups, or one
you choose with Backup folder > Change... (remembered; e.g. on
another drive). "Back up now" makes one straight away, "Open" opens
the folder, and "Default" goes back to _Settings\Backups. If the
chosen folder can't be used (e.g. a drive that isn't connected),
the default is used and the Log says so. The buttons along the bottom of
the Settings tab (Reset, Updates, Scripts, Other settings, Save) are
evenly spaced.

### Patch 39: History crash fix

AITool could close by itself a few seconds or minutes after starting
("Operations that change non-concurrent collections must have
exclusive access" in Windows' Application log), History pictures
could stop changing when you clicked a row (the mask stayed on the
old camera), and Settings > Save could close AITool ("Interface not
registered").
The cause: while AITool started, an Application.DoEvents() (to draw
the splash screen) ran before the main message loop, and when it
ended Windows Forms took the window thread's synchronization context
away. Without it, code that waits for something carries on on a
background thread, and changed the History list and the Settings tab
from there. Now AITool puts it back straight after, checks for it
every half second (logging "Warn: The window's synchronization
context was missing" if it ever has to put it back), and the History
list and Save make their changes on the window's own thread.
Also: AITool warned about a second copy only if it was started from
the same folder. Now it warns about any other AITool that's running,
wherever it was started from (e.g. an old copy elsewhere).
Also: AITool paused for a second or more every few seconds. Each time
rows were added to the History list (or a filter changed), it checked
every row against the filters, and for every row asked Windows for
the camera list's text ("All Cameras"), which is slow. Now it reads
it once and remembers it.
And on the Cameras tab it paused about half a second for every
picture: the camera stats line ("Alerts: ...") sized itself to its
text, so each change made Windows lay out the whole tab again. It
keeps a fixed size now, and like the Overview tab's "Processing..."
line and the status bar, it's only changed when its text changes
(the status bar at most once a second).
The Cameras tab's camera list also made a column for every one of a
camera's ~100 settings (and the History list one for each of ~20).
Only Name shows in that narrow list, but every cell was drawn each
time the list was redrawn, and sized each time you went onto the
tab. Now, if a list's saved columns can't be put back (nothing saved,
or an update added settings so they no longer match) or nearly all
of them show, only a few are shown: Name for cameras; Date, Camera,
Success, Person, Detections and Size for History. Otherwise the
columns you chose (right-click the list's header; up to 20) are
kept.

A damaged picture could also lock AITool up. When a picture opened
but couldn't be read, AITool tried it again and again, for ever:
the time limit meant to stop it was reset on every try. Clicking
such a picture in History froze the whole window; in the normal
queue, that worker stopped handling new pictures. Now a picture
that can't be read is tried 4 more times, a quarter of a second
apart (in case Blue Iris is still writing it), then skipped with
an "Image is corrupt" line in the Log.

Pictures could also be checked twice, and the one before them lost.
The picture queue kept the picture it was handling in one variable
for the whole loop, and the task that checks it only read that
variable when it started, a moment later. When two pictures arrived
together (e.g. a burst from one camera), the loop had already moved
on to the second, so the task checked the second picture: it was
sent to the AI twice (History kept one; "File already existed in
dictionary" in a debug log), and the first was never checked at
all, so it could never alert. A picture sent back after a server
error could also be the wrong one. Each picture now has its own.

### Patch 40: Size learning

A camera can learn its objects' Min % / Max % sizes by itself.
Open Scripts > Size Learning (the Scripts button next to Updates, or
History's right-click menu), pick a camera and tick "Learn size
limits for 7 days" (or "Start all cameras").
- While learning, that camera's Min % / Max % don't block its main
  relevant objects, so it sees the real range of sizes.
- Every 10 minutes it works out each object's limits from the sizes
  in History since it started: Max = largest + 10% of it, Min =
  smallest - 10% of it, leaving out the top and bottom 2% of sizes
  so one odd detection doesn't set a limit, once an object has 20
  detections (all four can be changed in the window). Each change is
  logged ("Size learning: Gate / Car: Max 67% -> 61% ...").
- The window shows, at any time, each object's detections, smallest
  and largest sizes, its Min % / Max % now and as learned, and its 5
  largest and 5 smallest pictures. Double-click one to see it with
  its box drawn; "Mark as wrong" leaves it out (as History's "Mark
  as Wrongly Relevant" does), and the limits are worked out again.
- "Sort" lists the objects alphabetically, or active first:
  switched-on objects with detections (most first), then switched-on
  objects with none yet, then switched-off objects (greyed out).
- When the days are up the limits are set one last time, learning
  switches itself off, and the window opens for that camera.
"Set these limits now" sets the learned limits on a camera that isn't
learning, from its last days of History.


### Patch 41: Automatic update check

Check for updates has "Check automatically: Off / Daily / Weekly /
Monthly" (Daily to start with). A couple of minutes after AITool
starts, and then whenever a check is due, it looks up the newest
release (one quick lookup on GitHub). If it's newer than the AITool
you're running, a message says so ("AITool 3.5.30 is available (you
have 3.4.21)"): Yes downloads it and installs it straight away
(AITool closes and the installer runs; if the download fails, Check
for updates opens instead), No reminds you at the next check, Cancel
skips that version. When
AITool is minimised to the tray, the note comes from the tray icon
instead (click it to open Check for updates). Builds made on your PC
(3.0.0) aren't told about releases, as their number can't be
compared; the check is just logged.
After Yes, or Download > OK, the next start checks the update was
installed.
If AITool is still the older version (for example the installer was
cancelled), it says so and opens your Downloads folder with the
installer selected.
The message also lists what's new (the "What's new" part of the
release pages, as plain text). If you've missed some releases, it
lists what's new in each of them since your version, newest first,
under its number ("In 3.19:", "In 3.18:"...). A long list is cut
short with a note of what's left out ("see the release pages").

### Patch 42: History fills the window

On some PCs the History list and picture stayed small in the
top-left corner instead of filling the window, for example when the
window was maximised. Now the window's tabs, the History toolbar, the
list and the picture are docked, so they always fill the window.
Each time History is opened at a new window size, a "History
layout:" line in the Log says what sizes were used. (Drag the divider
between the list and the picture to set the list's width; it's
remembered.)

### Patch 43: Phone page

A web page served by AITool, for a phone (Android or iPhone) or any
browser on your home network. Switch it on in Settings tab > Other
settings > Phone page: tick On, a port (8095 to start with), and
Users... for who can log in. Each user has a name and password
(stored only as a one-way hash) and is either Full or View only.
Other settings shows the address to open on the phone, e.g.
http://192.168.1.20:8095/ ("Add to Home Screen" makes it open like
an app). It has three tabs:
- History: newest first, with a camera list and Filters (the same
  as the History tab: only relevant or only false / irrelevant;
  People, Animals and Vehicles; only skipped; only masked; marked
  wrongly relevant shown, hidden or only those; Day and Time). Tap a
  picture to see it with its boxes drawn, and step through them.
  Under it is each object the AI found; Full users can mark one as
  wrong (as History's right-click menu does), mark or unmark the
  whole picture, or make a static mask where an object is.
- Cameras: each camera watching, paused (until when) or off; Full
  users can pause one for 30 minutes, 1 hour or 4 hours, or resume
  it, or pause / resume them all.
- Settings (Full users): a menu of AITool's settings (General,
  History, Telegram, Pushover, MQTT, Advanced), Cameras and AI
  servers, each with tabs: e.g. a camera's General, Alerts, Objects
  (each relevant object's confidence, Min / Max size % and times)
  and Advanced (every other simple setting, by its settings-file
  name). A change is saved straight away, and AITool's Settings and
  Cameras tabs show it too. Passwords and keys are never shown.
The Log says who paused a camera, marked a picture or changed a
setting. Away from home, use a VPN (e.g. Tailscale) rather than
opening a port on your router. Windows may ask whether to allow
AITool on networks: allow it for private networks.

### Patch 44: Windows service

AITool can run as a Windows service, like Blue Iris's: it starts
with Windows before anyone logs in, carries on when you log off,
and shows in Services (services.msc) as "AITool". Set it up in
Settings tab > Other settings > Windows service > Install...
(Windows asks for permission). That AITool then closes, and the
service starts in its place. It starts a little after Windows
does, and if AITool stops unexpectedly (or is told to restart,
e.g. by Telegram), Windows starts it again.
A service has no window, so while it runs AITool doesn't ask
anything: an update it finds, or a repaired Min/Max limit, goes in
the Log instead. See History and cameras on the phone page.
It doesn't save its (unseen) window's size, position or History
columns either, so AITool's window opens as you left it.
Only one AITool can run, so opening AITool while the service runs
asks: Yes: stop the service and open AITool here, or No: leave the
service running.
Closing AITool (the X, or Exit in the tray menu) while the service
is stopped, and set to start with Windows (Automatic), asks (naming
the service): Yes: close this window and start the
service; No: close AITool completely (the service starts again with
Windows); Cancel: don't close. It replaces "Stop and close AI
Tool?" then. A service set to Manual or Disabled isn't asked about.
(If AITool was started at log in by Start with
Windows, it just doesn't open; Install turns Start with Windows
off.) Remove... takes the service away again.
The installer stops any AITool service (AITool's own or e.g. NSSM's)
while it updates AITool and starts it again afterwards; uninstalling
AITool removes AITool's own service.
A new service runs as Windows' own System account, so it can't see
mapped network drives: give network folders as \\computer\share
(or set your own account in Services > AITool > Log On).
Already run AITool as a service another way (e.g. with NSSM)? It's
found whatever it's called (any service that runs AITool.exe). The
row then says "set up with nssm.exe" and Install... becomes
Switch...: it changes that service to AITool's own, keeping the
account it logs on as (and its saved password); NSSM isn't deleted.
Until you switch, the NSSM service still works: AITool notices it's
been started by a service and doesn't ask anything, and opening
AITool while it runs offers to stop it, as above.
Under NSSM, AITool isn't asked anything when NSSM closes it. But
NSSM only waits about 1.5 seconds before forcing a program shut,
which is too short for AITool to finish saving ("Program did not
shutdown gracefully" in the Log when it's next opened). Switch...
fixes that (AITool's own service allows up to a minute), or give
NSSM longer: nssm set <name> AppStopMethodWindow 30000 (in an
administrator PowerShell, with the full path to nssm.exe).

### Patch 45: Help

AITool has a Help, like Blue Iris's: a short history of AITool, how
it works, first-time set-up (an AI server, Blue Iris, AITool's
Settings tab, your cameras, testing), and every screen and setting
in full (History, Cameras, Relevant Objects, masks, actions and
their variables, AI servers, Other settings, the phone page, the
Windows service, Size Learning and the scripts, updates, files and
folders), with tips and troubleshooting. It's one web page,
Help\AITool-Help.html in AITool's folder, with a contents list down
the side; it opens in your web browser and can be printed.
Open it with the new Help button at the bottom of the Settings tab
(between Other settings and Save), Help in the tray icon's menu, or
F1. The installer's last page has "Open the AITool Help" next to
starting AITool: ticked the first time, then as you left it at your
last install.

### Patch 46: Objects your servers can find

Each kind of AI server only finds certain objects: e.g. CodeProject.
AI's ipcam-general model only finds Person and Vehicle. The Relevant
Objects window now hides the objects none of the camera's switched-on
AI servers can find (TV, Bench, Bear... and with ipcam-general even
Car and Truck). A button on its toolbar says how many ("31 hidden: no
AI server finds them"); click it to show them all, and hover for what
the servers can find. Nothing is deleted: hidden objects keep their
settings and come back by themselves if a server that can find them
is added. Nothing is hidden if any of the camera's servers uses a
custom model or a service whose objects aren't known (DOODS, AWS,
SightHound). The phone page's camera Objects tab hides them too.
The other way round: an object a server CAN find that isn't in a
camera's list was an "unknown object" and could never alert. ipcam-
general calls every car, van and lorry "Vehicle", which isn't in
AITool's list, so vehicles never alerted with it. Such objects are
now added to each of the camera's lists (Relevant Objects, Telegram,
Pushover, MQTT, dynamic masking), when AITool starts and when the AI
servers window is closed: Vehicle with that list's Car settings if
Car is switched on, anything else switched off. The Log says what
was added.
Also: a refinement server (e.g. the plate reader) only checked
objects in its list, such as Car or Truck, so it never saw
ipcam-general's "Vehicle". A Vehicle now goes to a refinement server
whose list has any vehicle. "Vehicle" also counts as a vehicle in
History's Vehicles filter (and the phone page's). And a refinement
server whose list included "Person" (e.g. a face server) was sent
EVERY relevant object, not just people; now only people.
Also: the phone page's Apply button (filters) is blue, so it stands
out; the page no longer shows an extra scroll bar in Firefox
(the History list behind an open picture no longer scrolls); the
filter panel scrolls by itself if it's taller than the window, so
Apply can always be reached; and the Vehicles filter (phone page
and History tab) has "Vehicle", for models like ipcam-general.

### Patch 47: Only the notification services you use

Telegram, Pushover and MQTT only show on the camera screens once
they're set up on the Settings page with everything they need to
send: a Telegram token AND chat ID, a Pushover API key AND user key,
or an MQTT server other than the example "mqtt:1883" (its user and
password are optional). That's the
camera's Actions window, the Pause window, the Telegram Chat ID
Override on the Cameras tab and the phone page's camera Alerts. A
service any camera already has turned on always shows. The Send
Errors boxes for Telegram and Pushover only show once both their
boxes are filled in.
MQTT is now on the Settings page too, under Pushover: Server:Port,
User and Password, and More... for TLS, client ID, last will and a
test message. (The Settings link on the Actions window still works
and keeps both places the same.)
Telegram, Pushover and MQTT each have a new tick box on the Actions
window: "Same objects as the camera", at the top right of each
section next to Triggering Objects. Ticked, the service alerts for
the camera's own Relevant Objects, so you only set them up once;
untick it to choose different ones with Triggering Objects. New
cameras start ticked (on a new install, and cameras added later). On cameras you already have it's ticked only
where the service's list was already the same as the camera's, so
nothing changes for you.
The settings file is smaller: a service's object list isn't saved
when it's ticked, or when the service isn't set up. If you set a
service up later, its list starts as a copy of the camera's.
Also: a Pushover object list could be rebuilt from the Telegram
setting by mistake; fixed.

### Patch 48: Objects servers find, part 2 (custom models, and Remove)

Patch 46 hides objects none of a camera's AI servers can find. But a
server can run extra models of its own behind a standard address
(e.g. a delivery-van model finding Amazon, FedEx, UPS, USPS and DHL
alongside ipcam-general), and AITool couldn't know, so those objects
were hidden too. Now:
- Any object a server actually returns is remembered, and never
  hidden again. It's also added to the cameras' lists, switched off,
  for you to switch on. The Log says "which AITool didn't know it
  could".
- For objects it hasn't returned yet, the AI server's settings have
  a new "Also finds" box: type them with commas between (e.g.
  amazon, fedex, ups). Hover over its label to see what's already
  been remembered.
And hidden objects can now be removed for good: Remove... next to
the "N hidden" button in Relevant Objects. It asks whether to remove
them from that list only, or from every list of every camera (each
camera going by its own AI servers). Removed objects lose their
settings; Add Defaults puts the standard objects back. A list is
never emptied. It reminds you to fill in "Also finds" first if a
server runs its own custom model.
Also: in Relevant Objects, Add Defaults now fits its text and lines
up with Reset (at larger Windows text sizes it only showed "Add"),
and the hidden button (now just e.g. "31 hidden") and Remove... sit
next to Down, so they aren't pushed off the end of a narrow window.
Also: each camera's "last picture" copy (_Settings\LastCamImages,
used by the mask windows) could fail with "being used by another
process" when two pictures from the same camera were analysed at
once; it's now written safely, and a picture that's busy is simply
tried again later. It's also refreshed once an hour for EACH camera:
one shared timer meant most cameras' copies were rarely updated.
Also: the Camera Actions window fills the window when it's made
bigger or maximised (the sections and long boxes widen, and the
Trigger and Cancel URL boxes get taller). Small option windows with
nothing to stretch (Pause, MQTT Settings, Prediction Tolerances,
Advanced dynamic masking, Annotation Adjust) now have a fixed size
instead of showing a big empty area when maximised.

### Optional extras (not in the releases)

- **Training data:** collects pictures marked as wrongly relevant, to train a better AI model later.
