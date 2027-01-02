using System;
using System.Collections.Generic;
using System.Linq;

using static AITool.AITOOL;

namespace AITool
{
    //---------------- Objects your AI servers can find (patch 46) ----------------
    //Each type of AI server can only find certain objects: e.g. CodeProject.AI's ipcam-general model only finds
    //"Person" and "Vehicle", so a camera's "TV", "Bench" and "Bear" can never be found. The Relevant Objects lists
    //(and the phone page) can hide those, without deleting them: their settings are kept, so if a server that can
    //find them is added later, they show again exactly as they were.
    //
    //And the other way round: an object a server CAN find that isn't in a camera's list (e.g. "Vehicle" from
    //ipcam-general) would be an "unknown object" and could never alert, so it's added (see AddFindableObjects).
    public static class ServerLabels
    {
        //The 80 objects of the standard (COCO) models: CodeProject.AI / DeepStack "Objects", YOLOv5/v8 default
        private static readonly string[] Coco = {
            "person", "bicycle", "car", "motorcycle", "airplane", "bus", "train", "truck", "boat", "traffic light",
            "fire hydrant", "stop sign", "parking meter", "bench", "bird", "cat", "dog", "horse", "sheep", "cow",
            "elephant", "bear", "zebra", "giraffe", "backpack", "umbrella", "handbag", "tie", "suitcase", "frisbee",
            "skis", "snowboard", "sports ball", "kite", "baseball bat", "baseball glove", "skateboard", "surfboard",
            "tennis racket", "bottle", "wine glass", "cup", "fork", "knife", "spoon", "bowl", "banana", "apple",
            "sandwich", "orange", "broccoli", "carrot", "hot dog", "pizza", "donut", "cake", "chair", "couch",
            "potted plant", "bed", "dining table", "toilet", "tv", "laptop", "mouse", "remote", "keyboard",
            "cell phone", "microwave", "oven", "toaster", "sink", "refrigerator", "book", "clock", "vase", "scissors",
            "teddy bear", "hair drier", "toothbrush" };

        //CodeProject.AI's IP camera models (MikeLud's)
        private static readonly string[] IpcamGeneral = { "person", "vehicle" };
        private static readonly string[] IpcamDark = { "bicycle", "bus", "car", "cat", "dog", "motorcycle", "person" };
        private static readonly string[] IpcamAnimal = { "bird", "cat", "dog", "horse", "sheep", "cow", "bear", "deer", "rabbit", "raccoon", "fox", "skunk", "squirrel", "pig" };
        private static readonly string[] IpcamCombined = { "person", "bicycle", "car", "motorcycle", "bus", "truck", "bird", "cat", "dog", "horse", "sheep", "cow", "bear", "deer", "rabbit", "raccoon", "fox", "skunk", "squirrel", "pig" };

        //refinement servers
        private static readonly string[] Plate = { "license plate", "plate" };
        private static readonly string[] Face = { "face" };

        //Set when a server returns an object it wasn't known to find: the main window then adds it to the cameras' lists
        public static volatile bool NewObjectsSeen = false;

        /// <summary>
        /// Called with every server's results: remembers objects a server with a known list returns that aren't on
        /// that list (e.g. "amazon" from a delivery model the CodeProject.AI server runs behind ipcam-general), so
        /// they're never hidden. Not for refinement servers (plate/face results aren't objects to alert on).
        /// </summary>
        public static void LearnFrom(ClsURLItem url, IEnumerable<ClsPrediction> preds, Camera cam)
        {
            try
            {
                if (url == null || preds == null || url.UseAsRefinementServer)
                    return;
                string[] known = LabelsFor(url);
                if (known == null || known == Plate || known == Face)
                    return;
                List<string> labels = preds.Where(p => p != null && p.Label.IsNotEmpty())
                                           .Select(p => p.Label.Trim())
                                           .Where(l => !known.Any(k => k.Equals(l, StringComparison.OrdinalIgnoreCase)))
                                           .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (labels.Count == 0)
                    return;
                List<string> added = url.RememberObjects(labels);
                if (added.Count > 0)
                {
                    NewObjectsSeen = true;
                    Log($"Info: '{url.CurSrv}' found {string.Join(", ", added.Select(a => $"'{a}'"))}, which AITool didn't know it could (probably a custom model on the server). It won't be hidden from the Relevant Objects lists.", url.CurSrv, cam);
                }
            }
            catch (Exception ex)
            {
                Log($"Debug: Remembering the objects a server found: {ex.Msg()}");
            }
        }

        //objects that are never hidden: "Everything", a new blank entry
        private static bool NeverHidden(string name) =>
            string.IsNullOrWhiteSpace(name) || name.EqualsIgnoreCase("everything") || name.EqualsIgnoreCase("new object");

        //What one server can find, or null if it could find anything (a custom model, scene, or a cloud service
        //with its own long list): then nothing is hidden.
        public static string[] LabelsFor(ClsURLItem url)
        {
            if (url == null)
                return null;

            //A server whose address asks for a model by name, whatever type it was added as
            //(e.g. "CodeProject AI (Objects)" with .../v1/vision/custom/ipcam-general)
            string u = (url.url ?? "").ToLowerInvariant();
            if (u.Contains("/custom/"))
            {
                if (u.Contains("/custom/ipcam-general")) return IpcamGeneral;
                if (u.Contains("/custom/ipcam-combined")) return IpcamCombined;
                if (u.Contains("/custom/ipcam-dark")) return IpcamDark;
                if (u.Contains("/custom/ipcam-animal")) return IpcamAnimal;
                if (u.Contains("/custom/license-plate")) return Plate;
                return null;   //another custom model: its objects aren't known
            }

            switch (url.Type)
            {
                case URLTypeEnum.CodeProject_AI:
                case URLTypeEnum.DeepStack:
                    return Coco;
                case URLTypeEnum.CodeProject_AI_IPCAM_General: return IpcamGeneral;
                case URLTypeEnum.CodeProject_AI_IPCAM_Combined: return IpcamCombined;
                case URLTypeEnum.CodeProject_AI_IPCAM_Dark: return IpcamDark;
                case URLTypeEnum.CodeProject_AI_IPCAM_Animal: return IpcamAnimal;
                case URLTypeEnum.CodeProject_AI_Plate: return Plate;
                case URLTypeEnum.CodeProject_AI_Faces:
                case URLTypeEnum.DeepStack_Faces:
                case URLTypeEnum.AWSRekognition_Faces:
                    return Face;
                default:
                    return null;   //custom, scene, DOODS, AWS objects, SightHound, other: could be anything
            }
        }

        //Everything the enabled servers that work for this camera can find (lower case), or null if any of them
        //could find anything (so nothing should be hidden)
        public static HashSet<string> FindableFor(Camera cam)
        {
            HashSet<string> ret = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool any = false;
            try
            {
                foreach (ClsURLItem url in AppSettings.Settings.AIURLList.ToList())
                {
                    if (url == null || !url.Enabled)
                        continue;
                    if (cam != null && !Global.IsInList(cam.Name, url.Cameras, TrueIfEmpty: true))
                        continue;
                    any = true;
                    string[] labels = LabelsFor(url);
                    if (labels == null)
                        return null;
                    foreach (string l in labels)
                        ret.Add(l);
                    //plus what it's been told or seen to find (e.g. a custom model running on the server)
                    foreach (string l in url.AllExtraObjects())
                        ret.Add(l);
                }
            }
            catch (Exception ex)
            {
                Log($"Debug: Working out which objects the AI servers can find: {ex.Msg()}");
                return null;
            }
            return any ? ret : null;   //no servers set up yet: hide nothing
        }

        //Could no server here find this object? (whether or not hiding is switched on)
        public static bool WouldHide(ClsRelevantObject ro, HashSet<string> findable)
        {
            if (ro == null || findable == null || NeverHidden(ro.Name))
                return false;
            return !findable.Contains(ro.Name.Trim());
        }

        //Should this object be hidden? (when hiding is switched on, and no server here can find it)
        public static bool IsHidden(ClsRelevantObject ro, HashSet<string> findable) =>
            AppSettings.Settings.HideObjectsNoServerFinds && WouldHide(ro, findable);

        //Adds objects the camera's AI servers can find but its lists don't have (e.g. "Vehicle" from ipcam-general,
        //"Deer" from ipcam-animal), so they aren't treated as unknown objects. In each list of the camera (Relevant
        //Objects, Telegram, Pushover, MQTT, dynamic masking): "Vehicle" copies that list's "Car" entry (switched on
        //or off, confidence, size and times) when the list has Car switched on; anything else is added switched
        //off, to switch on if wanted. A list with nothing switched on means "everything", so additions there are
        //switched off too. Returns the number of entries added.
        public static int AddFindableObjects()
        {
            int added = 0;
            try
            {
                foreach (Camera cam in AppSettings.Settings.CameraList.ToList())
                {
                    if (cam == null)
                        continue;
                    HashSet<string> findable = FindableFor(cam);
                    if (findable == null)
                        continue;

                    List<ClsRelevantObjectManager> lists = new List<ClsRelevantObjectManager>
                    {
                        cam.DefaultTriggeringObjects, cam.TelegramTriggeringObjects, cam.PushoverTriggeringObjects,
                        cam.MQTTTriggeringObjects, cam.maskManager?.MaskTriggeringObjects
                    };

                    foreach (ClsRelevantObjectManager rom in lists)
                    {
                        if (rom == null || rom.ObjectList == null || rom.ObjectList.Count == 0)
                            continue;   //an empty list means "everything": leave it alone

                        bool anyEnabled = rom.ObjectList.Any(o => o != null && o.Enabled);
                        foreach (string label in findable.OrderBy(l => l))
                        {
                            if (label.EqualsIgnoreCase("plate"))
                                continue;   //the plate reader's results are called "License Plate"
                            if (rom.ObjectList.Any(o => o != null && o.Name.Trim().EqualsIgnoreCase(label)))
                                continue;

                            string name = label.Equals("license plate", StringComparison.OrdinalIgnoreCase) ? "License Plate" : label.UpperFirst();
                            ClsRelevantObject car = rom.ObjectList.FirstOrDefault(o => o != null && o.Name.Trim().EqualsIgnoreCase("car") && o.Enabled);
                            ClsRelevantObject ro;
                            if (label.EqualsIgnoreCase("vehicle") && car != null && anyEnabled)
                            {
                                //Car's settings (not its size figures or hit counts, which are Car's own)
                                ro = new ClsRelevantObject(name)
                                {
                                    Enabled = car.Enabled,
                                    Trigger = car.Trigger,
                                    Priority = car.Priority,
                                    Threshold_lower = car.Threshold_lower,
                                    Threshold_upper = car.Threshold_upper,
                                    ActiveTimeRange = car.ActiveTimeRange,
                                    IgnoreImageMask = car.IgnoreImageMask,
                                    IgnoreDynamicMask = car.IgnoreDynamicMask,
                                    PredSizeMinPercentOfImage = car.PredSizeMinPercentOfImage,
                                    PredSizeMaxPercentOfImage = car.PredSizeMaxPercentOfImage
                                };
                                Log($"Added '{name}' to {cam.Name}'s {rom.TypeName} objects, with Car's settings: an AI server for this camera calls cars and other vehicles 'Vehicle'.");
                            }
                            else
                            {
                                ro = new ClsRelevantObject(name) { Enabled = false };
                                Log($"Added '{name}' (switched off) to {cam.Name}'s {rom.TypeName} objects: an AI server for this camera can find it. Switch it on in Relevant Objects if you want it to alert.");
                            }
                            rom.ObjectList.Add(ro);
                            added++;
                        }
                    }
                }
                if (added > 0)
                    AppSettings.SaveAsync(true);
            }
            catch (Exception ex)
            {
                Log($"Error: Adding objects the AI servers can find: {ex.Msg()}");
            }
            return added;
        }
    }
}
