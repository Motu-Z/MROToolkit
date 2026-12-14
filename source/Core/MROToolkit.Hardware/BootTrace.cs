using System.Diagnostics;

namespace MROToolkit.Hardware
{

    public static class BootTrace
    {
        private static readonly Stopwatch Watch = Stopwatch.StartNew();
        private static readonly object Gate = new();
        private static long _last;

        public static void Mark(string tag)
        {
            long now = Watch.ElapsedMilliseconds;
            lock (Gate)
            {
                long delta = now - _last;
                _last = now;
                Logger.WriteError("[boot-trace] " + tag + " · +" + delta + "ms（累计 " + now + "ms）");
            }
        }
    }
}
