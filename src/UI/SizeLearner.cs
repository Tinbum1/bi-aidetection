using System;
using System.Collections.Generic;
using System.Linq;

using static AITool.AITOOL;

namespace AITool
{
    //One size seen for an object: which History picture, which object in it, and its size (% of the picture)
    public class LearnedSize
    {
        public History Hist;
        public int Index;
        public double Percent;
        public DateTime Date => this.Hist?.Date ?? DateTime.MinValue;
    }

    //What has been learned for one of a camera's main relevant objects
    public class LearnedObject
    {
        public Camera Cam;
        public ClsRelevantObject RO;
        public string Name => this.RO?.Name ?? "";
        public string TimeRange => this.RO?.ActiveTimeRange ?? "";
        public List<LearnedSize> Sizes = new List<LearnedSize>();   //smallest first
        public int Count => this.Sizes.Count;
        public double? EdgeMin = null;   //smallest size, leaving out the bottom LearnSizesTrimPercent %
        public double? EdgeMax = null;   //largest size, leaving out the top LearnSizesTrimPercent %
        public double? NewMin = null;    //null until there are LearnSizesMinDetections sizes
        public double? NewMax = null;
        public List<LearnedSize> Largest(int n) => this.Sizes.AsEnumerable().Reverse().Take(n).ToList();
        public List<LearnedSize> Smallest(int n) => this.Sizes.Take(n).ToList();
    }

    //Learns each object's Min % / Max % size limits from the sizes seen in History while a camera is learning
    //(Camera.LearnSizes). Objects marked as wrongly relevant are left out, so marking one works the limits out again.
    public static class SizeLearner
    {
        public static List<LearnedObject> Analyse(Camera cam, DateTime? since = null)
        {
            List<LearnedObject> ret = new List<LearnedObject>();
            if (cam.IsNull() || cam.DefaultTriggeringObjects.IsNull() || HistoryDB.IsNull())
                return ret;

            DateTime fromDate = since ?? (cam.LearnSizesStart > DateTime.MinValue ? cam.LearnSizesStart : DateTime.Now.AddDays(-Math.Max(1, cam.LearnSizesDays)));

            //one entry per main relevant object (an object can be listed twice with different time ranges)
            foreach (ClsRelevantObject ro in cam.DefaultTriggeringObjects.ObjectList)
            {
                if (ro.Name.IsNotEmpty() && !ro.Name.Equals("NEW OBJECT", StringComparison.OrdinalIgnoreCase))
                    ret.Add(new LearnedObject { Cam = cam, RO = ro });
            }

            foreach (History h in HistoryDB.GetAllValues())
            {
                if (h.Date < fromDate || h.MarkedFalse || !string.Equals((h.Camera ?? "").Trim(), cam.Name, StringComparison.OrdinalIgnoreCase))
                    continue;
                List<ClsPrediction> preds = h.Predictions();
                for (int i = 0; i < preds.Count; i++)
                {
                    ClsPrediction p = preds[i];
                    if (p.Result != ResultType.Relevant || p.PercentOfImage <= 0 || h.IsObjectMarkedFalse(i))
                        continue;   //only real, unmasked, not-marked-wrong detections
                    LearnedObject lo = ret.FirstOrDefault(x => x.RO.Enabled && x.Name.Equals(p.Label, StringComparison.OrdinalIgnoreCase) && Global.IsTimeBetween(h.Date, x.TimeRange))
                                    ?? ret.FirstOrDefault(x => x.Name.Equals(p.Label, StringComparison.OrdinalIgnoreCase));
                    if (lo != null)
                        lo.Sizes.Add(new LearnedSize { Hist = h, Index = i, Percent = p.PercentOfImage });
                }
            }

            double trim = Math.Max(0, Math.Min(20, AppSettings.Settings.LearnSizesTrimPercent));
            foreach (LearnedObject lo in ret)
            {
                lo.Sizes = lo.Sizes.OrderBy(x => x.Percent).ToList();
                int n = lo.Sizes.Count;
                if (n == 0)
                    continue;
                int k = (int)Math.Floor(n * trim / 100.0);
                lo.EdgeMin = Math.Round(lo.Sizes[k].Percent, 2);
                lo.EdgeMax = Math.Round(lo.Sizes[n - 1 - k].Percent, 2);
                if (n >= Math.Max(1, AppSettings.Settings.LearnSizesMinDetections))
                {
                    lo.NewMax = Math.Round(Math.Min(100, lo.EdgeMax.Value * (1 + Math.Max(0, AppSettings.Settings.LearnSizesMaxMargin) / 100.0)), 2);
                    lo.NewMin = Math.Round(Math.Max(0, lo.EdgeMin.Value * (1 - Math.Max(0, Math.Min(100, AppSettings.Settings.LearnSizesMinMarginPercent)) / 100.0)), 2);
                    if (lo.NewMin > lo.NewMax)
                        lo.NewMin = lo.NewMax;
                }
            }
            return ret;
        }

        //Sets the learned limits on the objects; returns a line for each change (also logged)
        public static List<string> Apply(List<LearnedObject> learned)
        {
            List<string> changes = new List<string>();
            foreach (LearnedObject lo in learned)
            {
                if (!lo.NewMin.HasValue || !lo.NewMax.HasValue)
                    continue;
                string when = lo.Cam.DefaultTriggeringObjects.ObjectList.Count(x => x.Name.Equals(lo.Name, StringComparison.OrdinalIgnoreCase)) > 1 ? $" ({lo.TimeRange})" : "";
                if (Math.Round(lo.RO.PredSizeMaxPercentOfImage, 2) != lo.NewMax.Value)
                {
                    changes.Add($"{lo.Cam.Name} / {lo.Name}{when}: Max {lo.RO.PredSizeMaxPercentOfImage}% -> {lo.NewMax.Value}% (largest seen {lo.EdgeMax}%, {lo.Count} detections)");
                    lo.RO.PredSizeMaxPercentOfImage = lo.NewMax.Value;
                }
                if (Math.Round(lo.RO.PredSizeMinPercentOfImage, 2) != lo.NewMin.Value)
                {
                    changes.Add($"{lo.Cam.Name} / {lo.Name}{when}: Min {lo.RO.PredSizeMinPercentOfImage}% -> {lo.NewMin.Value}% (smallest seen {lo.EdgeMin}%, {lo.Count} detections)");
                    lo.RO.PredSizeMinPercentOfImage = lo.NewMin.Value;
                }
            }
            foreach (string c in changes)
                Log($"Size learning: {c}");
            return changes;
        }

        public static void Start(Camera cam, int days)
        {
            cam.LearnSizes = true;
            cam.LearnSizesStart = DateTime.Now;
            cam.LearnSizesDays = Math.Max(1, days);
            cam.LearnSizesLastRun = DateTime.MinValue;
            Log($"Size learning: started on {cam.Name} for {cam.LearnSizesDays} day(s). Its Min % / Max % won't block detections until it finishes.");
        }

        public static void Stop(Camera cam, string why)
        {
            if (!cam.LearnSizes)
                return;
            cam.LearnSizes = false;
            Log($"Size learning: stopped on {cam.Name} ({why}).");
        }

        public static DateTime EndTime(Camera cam) => cam.LearnSizesStart.AddDays(Math.Max(1, cam.LearnSizesDays));
    }
}
