using System;
using System.IO;

namespace F10Recorder
{
    // Device frames order the PCM; QPC places that stream on the shared A/V epoch.
    // Small timestamp jitter must never insert/drop native samples. The downstream
    // resampler reconciles the slowly corrected acquisition PTS with sample count.
    internal sealed class AudioPacketClock
    {
        internal const int MaximumErrorMilliseconds = 50;
        // Initialize resampling even at matching rates: lazy activation on the
        // first positive correction can reinitialize the resampler's PTS anchor.
        internal const string ResamplerFilter =
            "aresample=async=100:min_comp=0.001:min_hard_comp=0.1:comp_duration=1:flags=res";
        readonly int _rate;
        bool _isInitialized;
        ulong _expectedDevice;
        ulong _lastPosition;
        long _nominalNext, _lastObservation, _lastStart, _lastEnd;
        double _phase;
        double _pendingCorrectionSamples;
        long _uncertainFrames;

        internal AudioPacketClock(int sampleRate)
        {
            if (sampleRate <= 0)
            {
                throw new ArgumentOutOfRangeException("sampleRate");
            }
            _rate = sampleRate;
        }

        internal AudioPacketTime Map(ulong devicePosition, int frames, long qpcSample, bool timestampValid,
            bool discontinuity, int deviceRate = 0)
        {
            if (frames <= 0 || frames > _rate * 2)
            {
                throw new IOException("Invalid native audio packet size.");
            }
            if (discontinuity && !timestampValid)
            {
                throw new IOException("Cannot locate an audio discontinuity with an invalid timestamp; capture must restart.");
            }
            _uncertainFrames = timestampValid ? 0 : _uncertainFrames + frames;
            if (_uncertainFrames > _rate * 5L)
            {
                throw new IOException("Audio timestamps remained uncertain for more than five seconds; capture must restart.");
            }
            if (timestampValid && deviceRate != 0 && deviceRate != _rate)
            {
                // The device counts mix frames even when the audio engine
                // delivers converted PCM. Scale the absolute counter once,
                // never round and accumulate individual packet lengths.
                ulong raw = devicePosition;
                devicePosition = checked((ulong)Math.Round((decimal)raw * _rate / deviceRate));
                // Rounding at either end of a run of converted packets
                // can differ by one client frame. Keep the counted position
                // for this case only. Never accumulate the rounding error.
                if (_isInitialized && !discontinuity && raw > _lastPosition &&
                    Math.Abs((decimal)devicePosition - _expectedDevice) <= 1)
                {
                    devicePosition = _expectedDevice;
                }
                _lastPosition = raw;
            }
            if (_isInitialized && timestampValid && devicePosition < _expectedDevice && !discontinuity)
            {
                throw new IOException("Audio device position moved backwards without a discontinuity; capture must restart.");
            }
            bool boundary = !_isInitialized || (timestampValid && (devicePosition != _expectedDevice || discontinuity));
            long start;
            if (boundary)
            {
                if (!timestampValid)
                {
                    throw new IOException("Cannot establish an audio acquisition epoch from an invalid timestamp.");
                }
                start = qpcSample;
                if (_isInitialized && start < _lastEnd)
                {
                    throw new IOException("Audio device reset overlapped the preceding acquisition range; capture must restart.");
                }
                _nominalNext = start;
                _lastObservation = start;
                _phase = 0;
                _pendingCorrectionSamples = 0;
            }
            else
            {
                // Conservative policy for TIMESTAMP_ERROR: ignore both reported
                // timing fields and continue counted frames. The next trustworthy
                // packet must reconcile its counter; this is not a native guarantee.
                // Check every trustworthy observation. Waiting for the next
                // slow drift correction can hide a jump during a short clip.
                double error = qpcSample - (_nominalNext + _phase);
                if (timestampValid && Math.Abs(error) > _rate * (MaximumErrorMilliseconds / 1000.0))
                {
                    throw new IOException("Audio clock changed without a device discontinuity. Capture must restart.");
                }
                if (timestampValid && _nominalNext - _lastObservation >= _rate)
                {
                    double limit = _rate / 1000.0;
                    _pendingCorrectionSamples = Math.Clamp(error * .1, -limit, limit);
                    _lastObservation = _nominalNext;
                }
                // A short packet may carry only part of the one-second
                // correction. Spread the rest over following packets without
                // losing it or moving back across a shorter preceding packet.
                long previousFrames = _lastEnd - _lastStart;
                if (timestampValid && _pendingCorrectionSamples != 0 && previousFrames > 1)
                {
                    double limit = Math.Min(frames, previousFrames) / 4.0;
                    double step = Math.Clamp(_pendingCorrectionSamples, -limit, limit);
                    _phase += step;
                    _pendingCorrectionSamples -= step;
                }
                start = checked(_nominalNext + (long)Math.Round(_phase));
                if (start <= _lastStart)
                {
                    throw new IOException("Audio acquisition timestamps did not advance; capture must restart.");
                }
            }
            _nominalNext = checked(_nominalNext + frames);
            _expectedDevice = checked((timestampValid ? devicePosition : _expectedDevice) + (ulong)frames);
            _lastStart = start;
            _lastEnd = checked(start + frames);
            _isInitialized = true;
            return new AudioPacketTime { Start = start, Boundary = boundary };
        }
    }

    internal struct AudioPacketTime
    {
        internal long Start;
        internal bool Boundary;
    }
}
