using System.Diagnostics;

namespace MoarPlumes
{
    /// <summary>
    /// Zero-idle-cost telemetry and A/B benchmark metrics.
    /// Stopwatch syscalls are strictly gated by <see cref="MeasureTimings"/> (only true when the overlay is open).
    /// </summary>
    internal sealed class MoarPlumesStats
    {
        private const double EmaAlpha = 0.08;
        private static readonly double TicksToUs = 1_000_000.0 / Stopwatch.Frequency;

        public bool MeasureTimings;

        public int RegisteredModules;
        public int CompiledModules;
        public int ActiveModulesThisFrame;
        public int SleepingModulesThisFrame;
        public int LodSkippedModulesThisFrame;
        public int FallbackIntegratorsCount;
        public int TotalCurvesCompiled;
        public int TotalIntegratorsCompiled;
        public bool EditorBypassActive;

        public int PotentialWritesThisFrame;
        public int DirtyWritesThisFrame;
        public int QueueChecksThisFrame;
        public int QueueWritesThisFrame;
        public int NativeOverflowCount;

        public double BurstFrameUs;
        public double BurstKernelOnlyUs;
        public double StockFrameUs;
        public int BurstSampleCount;
        public int StockSampleCount;

        private long _stockAccumTicks;
        private int _stockAccumFrame = -1;

        public double SavedWritePercent
        {
            get
            {
                if (PotentialWritesThisFrame <= 0)
                    return 0.0;
                double saved = 1.0 - (double)DirtyWritesThisFrame / PotentialWritesThisFrame;
                if (saved < 0.0) saved = 0.0;
                if (saved > 1.0) saved = 1.0;
                return saved * 100.0;
            }
        }

        public double SavedQueuePercent
        {
            get
            {
                if (QueueChecksThisFrame <= 0)
                    return 0.0;
                double saved = 1.0 - (double)QueueWritesThisFrame / QueueChecksThisFrame;
                if (saved < 0.0) saved = 0.0;
                if (saved > 1.0) saved = 1.0;
                return saved * 100.0;
            }
        }

        public void RecordBurstFrame(long totalTicks, long kernelTicks)
        {
            double totalUs = totalTicks * TicksToUs;
            double kernelUs = kernelTicks * TicksToUs;
            if (BurstSampleCount == 0)
            {
                BurstFrameUs = totalUs;
                BurstKernelOnlyUs = kernelUs;
            }
            else
            {
                BurstFrameUs += (totalUs - BurstFrameUs) * EmaAlpha;
                BurstKernelOnlyUs += (kernelUs - BurstKernelOnlyUs) * EmaAlpha;
            }
            BurstSampleCount++;
        }

        public void AccumulateStockModuleTicks(int frameCount, long ticks)
        {
            if (_stockAccumFrame != frameCount)
            {
                if (_stockAccumFrame >= 0 && _stockAccumTicks > 0)
                {
                    double us = _stockAccumTicks * TicksToUs;
                    if (StockSampleCount == 0)
                        StockFrameUs = us;
                    else
                        StockFrameUs += (us - StockFrameUs) * EmaAlpha;
                    StockSampleCount++;
                }
                _stockAccumFrame = frameCount;
                _stockAccumTicks = ticks;
            }
            else
            {
                _stockAccumTicks += ticks;
            }
        }

        public void FlushStockAccumIfNeeded(int currentFrame)
        {
            if (_stockAccumFrame >= 0 && _stockAccumFrame != currentFrame && _stockAccumTicks > 0)
            {
                double us = _stockAccumTicks * TicksToUs;
                if (StockSampleCount == 0)
                    StockFrameUs = us;
                else
                    StockFrameUs += (us - StockFrameUs) * EmaAlpha;
                StockSampleCount++;
                _stockAccumTicks = 0;
                _stockAccumFrame = -1;
            }
        }

        public void ResetBenchmarks()
        {
            BurstFrameUs = 0.0;
            BurstKernelOnlyUs = 0.0;
            StockFrameUs = 0.0;
            BurstSampleCount = 0;
            StockSampleCount = 0;
            _stockAccumTicks = 0;
            _stockAccumFrame = -1;
        }
    }
}
