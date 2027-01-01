using System;
using System.Collections.Generic;
using System.Linq;

using static AITool.AITOOL;

namespace AITool
{
    public class History
    {
        //filename|date and time|camera|detections|positions of detections|success
        //D:\BlueIrisStorage\AIInput\AIFOSCAMDRIVEWAY\AIFOSCAMDRIVEWAY.20200901_073513579.jpg|01.09.20, 07:35:15|AIFOSCAMDRIVEWAY|false alert||false
        //D:\BlueIrisStorage\AIInput\AILOREXBACK\AILOREXBACK.20200901_073516231.jpg|
        //      01.09.20, 07:35:17|
        //      AILOREXBACK|
        //      1x not in confidence range; 6x irrelevant : fire hydrant (47%); dog (42%); umbrella (77%); chair (98%); chair (86%); chair (60%); chair (59%); |
        //      1541,870,1690,1097;1316,1521,1583,1731;226,214,1231,637;451,1028,689,1321;989,769,1225,1145;882,616,1089,938;565,647,701,814;|
        //      false

        public DateTime Date { get; set; } = DateTime.MinValue;
        public string Camera { get; set; } = "";
        public bool Success { get; set; } = false;
        public string Detections { get; set; } = "";

        //Shown in History straight after Detections: each object's size as a % of the picture, largest first
        //(the same % the camera's Min/Max size limits use). Worked out from PredictionsJSON, not stored.
        private HistorySizes _size = null;
        [SQLite.Ignore]
        [Newtonsoft.Json.JsonIgnore]
        public HistorySizes Size
        {
            get
            {
                if (this._size == null)
                    this._size = HistorySizes.From(this);
                return this._size;
            }
        }
        //Worked out from Detections whenever they're read (whole words only), so rows already saved in History,
        //which may have the old wrong values stored, are right too. Values read from the database are ignored.
        public bool IsPerson { get { this.UpdateKinds(); return this._isPerson; } set { } }
        public bool IsVehicle { get { this.UpdateKinds(); return this._isVehicle; } set { } }
        public bool IsAnimal { get { this.UpdateKinds(); return this._isAnimal; } set { } }
        public bool WasMasked { get; set; } = false;
        public bool WasSkipped { get; set; } = false;
        public bool HasError { get; set; } = false;
        public bool IsFace { get { this.UpdateKinds(); return this._isFace; } set { } }
        public bool IsKnownFace { get; set; } = false;
        [SQLite.PrimaryKey, SQLite.Unique]  //cannot have indexed here also - pk auto creates index I think
        public string Filename { get; set; } = "";
        public string Positions { get; set; } = "";
        public string PredictionsJSON { get; set; } = "";
        public string AIServer { get; set; } = "";
        public long analysisDurationMS { get; set; } = 0;
        public string state { get; set; } = "";
        public bool MarkedFalse { get; set; } = false;   //marked by the user as "wrongly relevant" (History right-click menu)

        //Single objects marked as wrongly relevant when the rest of the picture is right (e.g. a real Person and a wrong Car):
        //their positions in PredictionsJSON, e.g. "1,3". When the whole picture is marked, MarkedFalse is used instead.
        public string MarkedFalseObjects { get; set; } = "";

        public HashSet<int> MarkedObjectIndexes()
        {
            HashSet<int> ret = new HashSet<int>();
            foreach (string s in (this.MarkedFalseObjects ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                if (int.TryParse(s, out int i) && i >= 0)
                    ret.Add(i);
            return ret;
        }

        /// <summary>True if the object at this position in Predictions() is marked wrongly relevant (or the whole picture is)</summary>
        public bool IsObjectMarkedFalse(int index) => this.MarkedFalse || this.MarkedObjectIndexes().Contains(index);

        /// <summary>Some objects (not the whole picture) are marked wrongly relevant</summary>
        [SQLite.Ignore]
        [Newtonsoft.Json.JsonIgnore]
        public bool HasMarkedObjects => !this.MarkedFalse && this.MarkedObjectIndexes().Count > 0;

        /// <summary>A copy of this entry pointing at another picture file (used to move a size record's entry to its kept copy).</summary>
        public History CloneWithFilename(string filename)
        {
            History h = (History)this.MemberwiseClone();
            h.Filename = filename;
            return h;
        }

        public List<ClsPrediction> Predictions()
        {
            List<ClsPrediction> ret = new List<ClsPrediction>();
            if (!string.IsNullOrEmpty(this.PredictionsJSON))
            {
                //I think we were storing predictions as json either due to something with sqlite db or for compatibility with original AITOOL
                ret = Global.SetJSONString<List<ClsPrediction>>(this.PredictionsJSON);
                if (ret != null)
                {
                    foreach (var pred in ret)
                    {
                        pred.UpdatePercent();
                    }
                }
                else
                {
                    ret = new List<ClsPrediction>();
                }
            }
            return ret;
        }


        public History()
        {
        }
        public History CreateFromCSV(string CSVLine)
        {
            //"filename|date and time|camera|detections|positions of detections|success"
            // 0        1             2      3          4                       5
            //d:\blueirisstorage\aiinput\aifoscamdriveway\aifoscamdriveway.20200919_195956172.jpg|19.09.20, 19:59:57|FOSCAMDRIVEWAY|false alert||False
            //d:\blueirisstorage\aiinput\aisunroom\aisunroom.20200920_102321242.jpg|20.09.20, 10:23:21|SUNROOM|Person 65%|336,587,513,717;|True
            //d:\blueirisstorage\aiinput\ailorexback\ailorexback.20200920_102343589.jpg|20.09.20, 10:23:44|LOREXBACK|2x irrelevant : Umbrella 72%; Dining table 43%|188,231,1174,583;471,765,881,988;|False


            string[] sp = CSVLine.Split('|');

            this.Camera = sp[2].Trim();
            this.Detections = sp[3];
            this.Filename = sp[0].Trim().ToLower();
            this.Positions = sp[4].Trim();

            bool suc = false;
            //20.09.20, 11:51:24

            if (bool.TryParse(sp[5], out suc))
            {
                this.Success = suc;
            }
            else
            {
                Log($"Error: Invalid bool in csv '{sp[5]}'");
            }

            //seems we are trying pretty hard here to get this non standard date back in a real DateTime...
            DateTime date1;

            suc = DateTime.TryParseExact(sp[1], AppSettings.Settings.DateFormat, null, System.Globalization.DateTimeStyles.None, out date1);
            if (suc)
            {
                this.Date = date1;
            }
            else
            {
                if (AppSettings.Settings.DateFormat != "dd.MM.yy, HH:mm:ss")
                {
                    suc = DateTime.TryParseExact(sp[1], "dd.MM.yy, HH:mm:ss", null, System.Globalization.DateTimeStyles.None, out date1);
                    if (suc)
                    {
                        this.Date = date1;
                    }
                }

            }

            if (!suc)
            {
                suc = DateTime.TryParse(sp[1], out date1);
                if (suc)
                {
                    this.Date = date1;
                }
                else
                {
                    Log($"Error: Invalid date in csv '{sp[1]}'");
                }

            }


            this.GetObjects();

            return this;

        }
        public History Create(string filename, DateTime date, string camera, string objects_and_confidence, string object_positions, bool Success, string PredictionsJSON, string AIServer, long analysisDurationMS, bool Trigger)
        {
            this.Filename = filename.Trim().ToLower();
            this.Date = date;
            this.Camera = camera.Trim();
            this.Detections = objects_and_confidence.Trim();
            this.Positions = object_positions.Trim();
            this.PredictionsJSON = PredictionsJSON;
            this.AIServer = AIServer;
            this.analysisDurationMS = analysisDurationMS;
            if (Trigger)
                this.state = "on";
            else
                this.state = "off";

            this.Success = Success; //this.Detections.Contains("%") && !this.Detections.Contains(':');

            this.GetObjects();

            return this;
        }
        private bool _isPerson, _isVehicle, _isAnimal, _isFace;
        private string _kindsFor = null;

        //Whole words only: before, "van" matched "irrele-VAN-t" (so every irrelevant row counted as a vehicle),
        //"car" matched "carrot", "cat" matched "located", etc.
        private static readonly System.Text.RegularExpressions.Regex PersonWords = new System.Text.RegularExpressions.Regex(@"\b(person|people)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex FaceWords = new System.Text.RegularExpressions.Regex(@"\bfaces?\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex VehicleWords = new System.Text.RegularExpressions.Regex(@"\b(vehicle|car|truck|pickup truck|bus|bicycle|motorcycle|motorbike|boat|suv|van|train|airplane|ambulance)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex AnimalWords = new System.Text.RegularExpressions.Regex(@"\b(dog|cat|bird|bear|sheep|cow|horse|elephant|zebra|pig|skunk|raccoon|rabbit|fox|giraffe|deer|squirrel|hedgehog|badger)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>True for a vehicle label such as 'Car', 'Truck' or 'Motorcycle' (whole words)</summary>
        public static bool IsVehicleName(string label) => !string.IsNullOrWhiteSpace(label) && VehicleWords.IsMatch(label);

        private void UpdateKinds()
        {
            string det = this.Detections ?? "";
            if (ReferenceEquals(det, this._kindsFor))
                return;
            string tmp = det.ToLower().Replace("teddy bear", "teddy");
            this._isPerson = PersonWords.IsMatch(tmp);
            this._isFace = FaceWords.IsMatch(tmp);
            this._isVehicle = VehicleWords.IsMatch(tmp);
            this._isAnimal = AnimalWords.IsMatch(tmp);
            this._kindsFor = det;
        }

        private void GetObjects()
        {
            string tmp = this.Detections.ToLower();

            //person,   bicycle,   car,   motorcycle,   airplane,
            //bus,   train,   truck,   boat,   traffic light,   fire hydrant,   stop_sign,
            //parking meter,   bench,   bird,   cat,   dog,   horse,   sheep,   cow,   elephant,
            //bear,   zebra, giraffe,   backpack,   umbrella,   handbag,   tie,   suitcase,
            //frisbee,   skis,   snowboard, sports ball,   kite,   baseball bat,   baseball glove,
            //skateboard,   surfboard,   tennis racket, bottle,   wine glass,   cup,   fork,
            //knife,   spoon,   bowl,   banana,   apple,   sandwich,   orange, broccoli,   carrot,
            //hot dog,   pizza,   donot,   cake,   chair,   couch,   potted plant,   bed, dining table,
            //toilet,   tv,   laptop,   mouse,   remote,   keyboard,   cell phone,   microwave,
            //oven,   toaster,   sink,   refrigerator,   book,   clock,   vase,   scissors,   teddy bear,
            //hair dryer, toothbrush.


            this.UpdateKinds();

            //Ambulance, person, people, bear, fox, elephant, car, truck, pickup truck, SUV, van, bicycle, motorcycle,
            //motorbike, bus, license plate, dog, horse, boat, train, zebra, giraffe, cow, pig, skunk, raccoon, sheep, rabbit, cat

            this.WasMasked = tmp.Contains("mask");

            this.WasSkipped = tmp.Contains("skipped");

            this.HasError = tmp.Contains("error");
        }

    }

    /// <summary>The History "Size" column: shows e.g. "98.87% Car, 1.3% Person" and sorts by the largest size.</summary>
    public class HistorySizes : IComparable
    {
        public double Largest = -1;
        public string Text = "";

        public static HistorySizes From(History h)
        {
            HistorySizes ret = new HistorySizes();
            try
            {
                List<string> parts = new List<string>();
                List<ClsPrediction> preds = h.Predictions();
                preds.Sort((a, b) => b.PercentOfImage.CompareTo(a.PercentOfImage));
                foreach (ClsPrediction p in preds)
                {
                    if (p.PercentOfImage <= 0)
                        continue;  //older entries don't record the picture size
                    if (ret.Largest < 0)
                        ret.Largest = p.PercentOfImage;
                    parts.Add($"{Math.Round(p.PercentOfImage, 2)}% {p.Label}");
                }
                ret.Text = string.Join(", ", parts);
            }
            catch { }
            return ret;
        }

        public override string ToString() => this.Text;

        public int CompareTo(object obj) => obj is HistorySizes o ? this.Largest.CompareTo(o.Largest) : 1;
    }

    /// <summary>
    /// Keeps the pictures that hold each object's largest and smallest size (the figures the size report uses), so their
    /// History entries are never cleaned out: they can always be found and marked as wrongly relevant if they were false.
    /// A copy goes in _Settings\SizeRecords (Blue Iris may delete the original); when the original goes, the History entry
    /// is pointed at the copy. Copies that no longer hold a record are deleted when History is cleaned.
    /// </summary>
    public static class SizeRecords
    {
        public static string Folder => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(AppSettings.Settings.SettingsFileName), "SizeRecords");

        public static string KeptPath(string file) => System.IO.Path.Combine(Folder, System.IO.Path.GetFileName(file));

        public static bool IsKeptCopy(string file)
        {
            try
            {
                return string.Equals(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file)).TrimEnd('\\'), Folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        //Where the objects found in a kept picture are saved, so the size report can draw their boxes:
        //.predictions.json = everything found (from History), .record.json = just the object(s) that set a record
        public static string PredictionsJson(string file) => System.IO.Path.Combine(Folder, System.IO.Path.GetFileNameWithoutExtension(file) + ".predictions.json");
        public static string RecordJson(string file) => System.IO.Path.Combine(Folder, System.IO.Path.GetFileNameWithoutExtension(file) + ".record.json");

        public static void Keep(string file, ClsPrediction pred = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(file))
                    return;
                if (!IsKeptCopy(file) && System.IO.File.Exists(file))
                {
                    string dest = KeptPath(file);
                    if (!System.IO.File.Exists(dest))
                    {
                        System.IO.Directory.CreateDirectory(Folder);
                        System.IO.File.Copy(file, dest);
                    }
                }

                //the object that set the record, with its box
                if (pred != null)
                {
                    System.IO.Directory.CreateDirectory(Folder);
                    string rj = RecordJson(file);
                    List<ClsPrediction> list = new List<ClsPrediction>();
                    if (System.IO.File.Exists(rj))
                        list = Global.SetJSONString<List<ClsPrediction>>(System.IO.File.ReadAllText(rj)) ?? new List<ClsPrediction>();
                    list.RemoveAll(p => p.Label == pred.Label && p.XMin == pred.XMin && p.YMin == pred.YMin && p.XMax == pred.XMax && p.YMax == pred.YMax);
                    list.Add(pred);
                    System.IO.File.WriteAllText(rj, Global.GetJSONString(list));
                }
            }
            catch (Exception ex)
            {
                Log($"Debug: Couldn't keep a copy of size record picture '{file}': {ex.Message}");
            }
        }

        /// <summary>Saves everything found in each record picture (from its History entry), once, for the size report's boxes.</summary>
        public static void SavePredictions(ICollection<History> all, HashSet<string> current)
        {
            try
            {
                if (current.Count == 0)
                    return;
                System.IO.Directory.CreateDirectory(Folder);
                foreach (string name in current)
                {
                    string pj = PredictionsJson(name);
                    if (System.IO.File.Exists(pj))
                        continue;
                    History h = all.FirstOrDefault(x => string.Equals(System.IO.Path.GetFileName(x.Filename), name, StringComparison.OrdinalIgnoreCase));
                    if (h != null && !string.IsNullOrWhiteSpace(h.PredictionsJSON))
                        System.IO.File.WriteAllText(pj, h.PredictionsJSON);
                }
            }
            catch (Exception ex)
            {
                Log($"Debug: SizeRecords.SavePredictions: {ex.Message}");
            }
        }

        /// <summary>File names (no folder) of every picture that holds a largest or smallest size now.</summary>
        public static HashSet<string> CurrentNames()
        {
            HashSet<string> ret = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (Camera cam in AppSettings.Settings.CameraList.ToArray())
                {
                    if (cam?.DefaultTriggeringObjects?.ObjectList == null)
                        continue;
                    foreach (ClsRelevantObject ro in cam.DefaultTriggeringObjects.ObjectList.ToArray())
                    {
                        if (ro?.PercentSizeStats == null)
                            continue;
                        if (!string.IsNullOrWhiteSpace(ro.PercentSizeStats.MaxFile))
                            ret.Add(System.IO.Path.GetFileName(ro.PercentSizeStats.MaxFile));
                        if (!string.IsNullOrWhiteSpace(ro.PercentSizeStats.MinFile))
                            ret.Add(System.IO.Path.GetFileName(ro.PercentSizeStats.MinFile));
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"Debug: SizeRecords.CurrentNames: {ex.Message}");
            }
            return ret;
        }

        private static readonly HashSet<string> Tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>For records set before this was added: find their picture in History by camera, object and size.</summary>
        public static void Backfill(ICollection<History> all)
        {
            try
            {
                foreach (Camera cam in AppSettings.Settings.CameraList.ToArray())
                {
                    if (cam?.DefaultTriggeringObjects?.ObjectList == null)
                        continue;
                    List<History> camHist = null;

                    foreach (ClsRelevantObject ro in cam.DefaultTriggeringObjects.ObjectList.ToArray())
                    {
                        MovingCalcs mc = ro?.PercentSizeStats;
                        if (mc == null)
                            continue;

                        for (int which = 0; which < 2; which++)
                        {
                            bool isMax = which == 0;
                            decimal val = isMax ? mc.Max : mc.Min;
                            if (val <= 0 || !string.IsNullOrWhiteSpace(isMax ? mc.MaxFile : mc.MinFile))
                                continue;

                            string key = $"{cam.Name}|{ro.Name}|{ro.ActiveTimeRange}|{(isMax ? "max" : "min")}|{val}";
                            lock (Tried)
                            {
                                if (!Tried.Add(key))
                                    continue;   //looked for this one already
                            }

                            if (camHist == null)
                                camHist = all.Where(h => string.Equals((h.Camera ?? "").Trim(), cam.Name.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

                            DateTime when = isMax ? (DateTime)mc.LastMaxTime : (DateTime)mc.LastMinTime;
                            History best = null;
                            double bestSecs = double.MaxValue;
                            foreach (History h in camHist)
                            {
                                if ((h.Detections ?? "").IndexOf(ro.Name, StringComparison.OrdinalIgnoreCase) < 0)
                                    continue;
                                foreach (ClsPrediction p in h.Predictions())
                                {
                                    if (!string.Equals((p.Label ?? "").Trim(), (ro.Name ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                                        continue;
                                    if (Math.Abs(p.PercentOfImage - (double)val) > 0.006)
                                        continue;
                                    double secs = when > DateTime.MinValue ? Math.Abs((h.Date - when).TotalSeconds) : 0;
                                    if (secs < bestSecs)
                                    {
                                        best = h;
                                        bestSecs = secs;
                                    }
                                }
                            }

                            if (best != null)
                            {
                                if (isMax)
                                    mc.MaxFile = best.Filename;
                                else
                                    mc.MinFile = best.Filename;
                                Keep(best.Filename);
                                Log($"Debug: Found the picture holding {cam.Name} / {ro.Name} {(isMax ? "largest" : "smallest")} size ({val}%): {best.Filename}");
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"Debug: SizeRecords.Backfill: {ex.Message}");
            }
        }

        /// <summary>Deletes kept copies that no longer hold a record.</summary>
        public static void Tidy(HashSet<string> current)
        {
            try
            {
                if (!System.IO.Directory.Exists(Folder))
                    return;
                HashSet<string> bases = new HashSet<string>(current.Select(n => System.IO.Path.GetFileNameWithoutExtension(n)), StringComparer.OrdinalIgnoreCase);
                foreach (string f in System.IO.Directory.GetFiles(Folder))
                {
                    string fn = System.IO.Path.GetFileName(f);
                    string jsonBase = fn.EndsWith(".predictions.json", StringComparison.OrdinalIgnoreCase) ? fn.Substring(0, fn.Length - ".predictions.json".Length)
                                    : fn.EndsWith(".record.json", StringComparison.OrdinalIgnoreCase) ? fn.Substring(0, fn.Length - ".record.json".Length)
                                    : null;
                    bool keep = jsonBase == null ? current.Contains(fn) : bases.Contains(jsonBase);
                    if (!keep)
                    {
                        try { System.IO.File.Delete(f); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"Debug: SizeRecords.Tidy: {ex.Message}");
            }
        }
    }
}
