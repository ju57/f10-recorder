using System;

namespace F10Recorder
{
    // A save event uses the capture session's media epoch, independently of
    // FFmpeg's display-progress origin. A stopped session retains its first cutoff.
    internal sealed class ReplaySaveClock
    {
        readonly MediaClock _clock;
        readonly object _gate = new object();
        internal long EpochQpc
        {
            get
            {
                return _clock.QpcEpoch;
            }
        }
        internal long Frequency
        {
            get
            {
                return _clock.QpcFrequency;
            }
        }
        long? _stoppedAt;
        internal ReplaySaveClock(MediaClock mediaClock)
        {
            if (mediaClock == null)
            {
                throw new ArgumentNullException("mediaClock");
            }
            _clock = mediaClock;
        }
        internal double PositionAt(long triggerQpc)
        {
            lock (_gate)
            {
                // A trigger predating a replacement session cannot save its footage.
                if (triggerQpc < _clock.QpcEpoch)
                {
                    return 0;
                }
                long end = _stoppedAt.HasValue ? Math.Min(triggerQpc, _stoppedAt.Value) : triggerQpc;
                return (end - _clock.QpcEpoch) / (double)_clock.QpcFrequency;
            }
        }
        internal void StopAt(long qpc)
        {
            lock (_gate)
            {
                if (!_stoppedAt.HasValue)
                {
                    _stoppedAt = Math.Max(_clock.QpcEpoch, qpc);
                }
            }
        }
    }
}
