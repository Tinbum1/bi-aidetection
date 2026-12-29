using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

using Newtonsoft.Json;


namespace AITool
{
    public class MovingCalcs
    {

        [JsonIgnore]
        public ConcurrentQueue<Decimal> samples = new ConcurrentQueue<Decimal>();
        public int windowSize = 250;
        public int lastDayOfYear = 0;
        public int lastMonth = 0;
        [JsonIgnore]
        public Decimal sampleAccumulator { get; set; } = 0;
        [JsonProperty("Average")]
        public Decimal Avg { get; set; } = 0;
        [JsonIgnore]
        public string AvgS { get { return this.Avg.ToString("#####0"); } }
        public Decimal Min { get; set; } = 0;
        [JsonIgnore]
        public string MinS { get { return this.Min.ToString("#####0"); } }
        public Decimal Max { get; set; } = 0;
        [JsonIgnore]
        public string MaxS { get { return this.Max.ToString("#####0"); } }
        [JsonIgnore]
        public ThreadSafe.Integer Count { get; set; } = 0;
        public ThreadSafe.Integer CountToday { get; set; } = 0;
        public ThreadSafe.Integer CountMonth { get; set; } = 0;
        public Decimal Current { get; set; } = 0;
        [JsonIgnore]
        public ThreadSafe.DateTime TimeInitialized { get; set; } = DateTime.Now;
        public ThreadSafe.DateTime LastMaxTime { get; set; } = DateTime.MinValue;
        public ThreadSafe.DateTime LastMinTime { get; set; } = DateTime.MinValue;   //when the smallest value was seen
        //The picture that set the largest / smallest value (object sizes only). History keeps that picture (see SizeRecords),
        //so it can always be found and, if it was a false detection, marked as wrongly relevant.
        public string MaxFile { get; set; } = "";
        public string MinFile { get; set; } = "";
        public bool ShouldSerializeMaxFile() => !string.IsNullOrEmpty(this.MaxFile);   //only saved when set, to keep the settings file small
        public bool ShouldSerializeMinFile() => !string.IsNullOrEmpty(this.MinFile);
        public string ItemName { get; set; } = "Items";
        public bool IsTime { get; set; } = false;
        public string ToStringFormat { get; set; } = "#####0";
        public DateTime ResetTime { get; set; } = DateTime.MinValue;   //when these stats were last cleared ("Reset Size Stats")
        [JsonConstructor]
        public MovingCalcs() { this.UpdateDate(true); }
        public MovingCalcs(int windowSize, string itemName, bool IsTime, string ToStringFormat = "#####0")
        {
            this.ToStringFormat = ToStringFormat;
            this.windowSize = windowSize;
            this.ItemName = itemName;   //was ItemName = ItemName (assigned to itself)
            this.IsTime = IsTime;
        }

        //The running total (sampleAccumulator) isn't saved, but the recent samples can be. After loading,
        //rebuild the total from them; otherwise the average is worked out from a total that restarted at 0
        //divided by a count that didn't, and reads too low until the samples have all been replaced.
        [System.Runtime.Serialization.OnDeserialized]
        internal void OnDeserializedRebuildTotal(System.Runtime.Serialization.StreamingContext context)
        {
            lock (this.samples)
            {
                while (this.samples.Count > this.windowSize && this.samples.TryDequeue(out decimal _)) { }

                decimal total = 0;
                foreach (decimal sample in this.samples)
                    total += sample;

                this.sampleAccumulator = total;
                if (this.samples.Count > 0)
                    this.Avg = total / this.samples.Count;
            }
        }

        public void Clear()
        {
            this.lastDayOfYear = 0;
            this.lastMonth = 0;
            this.samples.Clear();
            this.Min = 0;
            this.Max = 0;
            this.Avg = 0;
            this.Count = 0;
            this.CountMonth = 0;
            this.CountToday = 0;
            this.Current = 0;
            this.TimeInitialized = DateTime.Now;
            this.sampleAccumulator = 0;
            this.LastMaxTime = DateTime.MinValue;
            this.LastMinTime = DateTime.MinValue;
            this.MaxFile = "";
            this.MinFile = "";
            this.ResetTime = DateTime.Now;

        }

        //Rebuilds the stats from a list of (time, value) items, oldest first - e.g. from History, leaving out
        //detections the user marked as wrongly relevant. ResetTime is kept.
        public void RebuildFrom(List<KeyValuePair<DateTime, decimal>> items, List<string> files = null)
        {
            lock (this.samples)
            {
                while (this.samples.TryDequeue(out decimal _)) { }
                this.sampleAccumulator = 0;
                this.Min = 0;
                this.Max = 0;
                this.Avg = 0;
                this.Count = 0;
                this.CountMonth = 0;
                this.CountToday = 0;
                this.Current = 0;
                this.LastMaxTime = DateTime.MinValue;
                this.LastMinTime = DateTime.MinValue;
                this.MaxFile = "";
                this.MinFile = "";

                DateTime now = DateTime.Now;
                for (int idx = 0; idx < items.Count; idx++)
                {
                    KeyValuePair<DateTime, decimal> item = items[idx];
                    string file = files != null && idx < files.Count ? files[idx] ?? "" : "";
                    decimal v = item.Value;
                    if (v <= 0)
                        continue;

                    this.Count++;
                    if (item.Key.Year == now.Year && item.Key.Month == now.Month)
                        this.CountMonth++;
                    if (item.Key.Date == now.Date)
                        this.CountToday++;

                    this.Current = v;
                    if (this.Min == 0 || v < this.Min)
                    {
                        this.Min = v;
                        this.LastMinTime = item.Key;
                        this.MinFile = file;
                    }
                    if (v > this.Max)
                    {
                        this.Max = v;
                        this.LastMaxTime = item.Key;
                        this.MaxFile = file;
                    }

                    this.samples.Enqueue(v);
                    this.sampleAccumulator += v;
                    while (this.samples.Count > this.windowSize && this.samples.TryDequeue(out decimal old))
                        this.sampleAccumulator -= old;
                }

                this.Avg = this.samples.Count > 0 ? this.sampleAccumulator / this.samples.Count : 0;
                this.lastDayOfYear = now.DayOfYear;
                this.lastMonth = now.Month;
            }
        }
        //Times of recent items, used for the per-minute rate (not saved in settings)
        [JsonIgnore]
        private readonly ConcurrentQueue<DateTime> _recentTimes = new ConcurrentQueue<DateTime>();
        [JsonIgnore]
        public int RateWindowMinutes { get; set; } = 15;

        private void RecordItemTime(DateTime now)
        {
            this._recentTimes.Enqueue(now);
            this.TrimRecentTimes(now);
        }

        private void TrimRecentTimes(DateTime now)
        {
            DateTime cutoff = now.AddMinutes(-this.RateWindowMinutes);
            while (this._recentTimes.TryPeek(out DateTime oldest) && oldest < cutoff)
                this._recentTimes.TryDequeue(out _);
        }

        /// <summary>
        /// Items per minute over the last RateWindowMinutes (or since start, if shorter).
        /// Previously this was "items counted today / minutes since AITool started", which drifted
        /// lower every day AITool kept running, because only the first half reset at midnight.
        /// </summary>
        public double ItemsPerMinute()
        {
            DateTime now = DateTime.Now;
            this.TrimRecentTimes(now);

            int recent = this._recentTimes.Count;
            if (recent == 0)
                return 0;

            double minutes = Math.Min(this.RateWindowMinutes, (now - this.TimeInitialized.GetValue()).TotalMinutes);
            return recent / Math.Max(minutes, 1.0);   //at least 1 minute, so the first few seconds don't show huge rates
        }
        public double ItemsPerSecond()
        {
            return this.ItemsPerMinute() / 60.0;
        }

        /// <summary>
        /// Counts an item without adding a sample to Min/Max/Avg
        /// (e.g. an image that went straight to an AI server with 0 ms queue wait).
        /// </summary>
        public void CountItem()
        {
            lock (this.samples)
            {
                this.Count++;
                this.CountToday++;
                this.CountMonth++;
                this.UpdateDate(false);
                this.RecordItemTime(DateTime.Now);
            }
        }


        public void AddToCalc(double newSample)
        {
            this.AddToCalc(Convert.ToDecimal(newSample));
        }
        public void AddToCalc(int newSample)
        {
            this.AddToCalc(Convert.ToDecimal(newSample));
        }
        public void AddToCalc(long newSample)
        {
            this.AddToCalc(Convert.ToDecimal(newSample));
        }
        public void UpdateDate(bool init)
        {
            if (DateTime.Now.DayOfYear != this.lastDayOfYear)
            {
                if (init)
                    this.CountToday = 0;
                else
                    this.CountToday = 1;

                this.lastDayOfYear = DateTime.Now.DayOfYear;

                if (DateTime.Now.Month != this.lastMonth)
                {
                    if (init)
                        this.CountMonth = 0;
                    else
                        this.CountMonth = 1;

                    this.lastMonth = DateTime.Now.Month;
                }
            }
        }
        /// <summary>Adds a size, noting the picture if it sets a new largest or smallest. True if it did.</summary>
        public bool AddToCalc(Decimal newSample, string file)
        {
            decimal oldMax, oldMin;
            lock (this.samples)
            {
                oldMax = this.Max;
                oldMin = this.Min;
            }
            this.AddToCalc(newSample);
            bool changed = false;
            lock (this.samples)
            {
                if (this.Max != oldMax && this.Max == newSample)
                {
                    this.MaxFile = file ?? "";
                    changed = true;
                }
                if (this.Min != oldMin && this.Min == newSample)
                {
                    this.MinFile = file ?? "";
                    changed = true;
                }
            }
            return changed;
        }

        public void AddToCalc(Decimal newSample)
        {

            lock (this.samples)
            {
                if (newSample > 0)
                {
                    this.Current = newSample;

                    this.Count++;
                    this.CountToday++;
                    this.CountMonth++;

                    this.UpdateDate(false);
                    this.RecordItemTime(DateTime.Now);

                    this.sampleAccumulator += newSample;
                    this.samples.Enqueue(newSample);

                    if (this.samples.Count > this.windowSize)
                    {
                        //this.sampleAccumulator -= this.samples.Dequeue();
                        if (samples.TryDequeue(out decimal dequeuedSample))
                        {
                            sampleAccumulator -= dequeuedSample;
                        }
                    }


                    if (this.sampleAccumulator > 0)  //divide by 0?
                        this.Avg = this.sampleAccumulator / this.samples.Count;

                    if (this.Min == 0 || newSample < this.Min)
                    {
                        this.Min = newSample;
                        this.LastMinTime = DateTime.Now;
                    }
                    //this.Max = Math.Max(newSample, this.Max);
                    if (newSample > this.Max)
                    {
                        this.Max = newSample;
                        this.LastMaxTime = DateTime.Now;
                    }

                }

            }

        }

        public override string ToString()
        {
            string ms = "";
            if (this.IsTime)
                ms = "ms";

            return $"{this.Count} {this.ItemName} | {this.CountToday} today | {this.CountMonth} Month | {this.ItemsPerMinute().ToString("#####0")}/MIN (Min={this.Min.ToString(this.ToStringFormat)}{ms},Max={this.Max.ToString(this.ToStringFormat)}{ms},Avg={this.Avg.ToString(this.ToStringFormat)}{ms},Last={this.Current.ToString(this.ToStringFormat)}{ms})";
        }
        public string ToStringShort()
        {
            string ms = "";
            if (this.IsTime)
                ms = "ms";

            return $"Cnt={this.Count},Min={this.Min.ToString(this.ToStringFormat)}{ms},Max={this.Max.ToString(this.ToStringFormat)}{ms},Avg={this.Avg.ToString(this.ToStringFormat)}{ms},Last={this.Current.ToString(this.ToStringFormat)}{ms}";
        }
    }

}

