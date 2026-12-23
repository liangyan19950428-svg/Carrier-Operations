using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace CarrierOperations.Runtime.UI
{
    // Disabled by default. Aggregate samples instead of logging every UI event.
    internal static class AviationPerformance
    {
        private sealed class Sample { internal int Calls; internal double Total, Maximum; }
        private sealed class Timer : IDisposable
        {
            private readonly string name; private readonly long start;
            internal Timer(string key) { name=key; start=Stopwatch.GetTimestamp(); }
            public void Dispose() { Add(name,(Stopwatch.GetTimestamp()-start)*1000.0/Stopwatch.Frequency); }
        }
        private sealed class Nothing : IDisposable { public void Dispose() {} }
        private static readonly IDisposable Empty=new Nothing();
        private static readonly Dictionary<string,Sample> Samples=new Dictionary<string,Sample>(StringComparer.Ordinal);
        private static long nextLog;
        internal static bool Enabled { get { return Main.Settings!=null && Main.Settings.EnableAviationPerformanceLogging; } }
        internal static IDisposable Measure(string name) { return Enabled?(IDisposable)new Timer(name):Empty; }
        internal static void Count(string name) { if(Enabled)Add(name,0); }
        private static void Add(string name,double milliseconds)
        {
            Sample value; if(!Samples.TryGetValue(name,out value))Samples[name]=value=new Sample();
            value.Calls++; value.Total+=milliseconds; value.Maximum=Math.Max(value.Maximum,milliseconds);
            long now=Stopwatch.GetTimestamp(); if(nextLog==0)nextLog=now+30*Stopwatch.Frequency;
            if(now<nextLog)return;
            foreach(KeyValuePair<string,Sample> item in Samples)
                Main.Log("[Aviation performance] "+item.Key+" calls="+item.Value.Calls+" total_ms="+item.Value.Total.ToString("0.00",System.Globalization.CultureInfo.InvariantCulture)+" max_ms="+item.Value.Maximum.ToString("0.00",System.Globalization.CultureInfo.InvariantCulture));
            Samples.Clear(); nextLog=now+30*Stopwatch.Frequency;
        }
    }
}
