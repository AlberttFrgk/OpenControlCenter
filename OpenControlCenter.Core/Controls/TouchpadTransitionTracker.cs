#nullable enable
using System;

namespace OpenControlCenter.Controls
{
    internal enum HardwareTouchpadAction
    {
        IgnoreSameStateEcho,
        ApplyWithShortcut,
        ApplyWithoutShortcut
    }

    /// <summary>Tracks touchpad toggle transitions, short same-state echo windows, and hardware hotkey correlation.</summary>
    internal sealed class TouchpadTransitionTracker
    {
        internal const double ToggleDebounceMs = 250.0;
        internal const double ToggleEchoSuppressMs = 300.0;
        internal const double SameStateEchoSuppressMs = 450.0;
        internal const double HardwareShortcutCorrelationMs = 300.0;
        internal const double PendingDesiredMs = 500.0;

        private readonly Func<double> _nowMs;
        private bool _lastAppliedState;
        private bool _hasLastAppliedState;
        private double _sameStateEchoUntilMs;
        private double _toggleEchoUntilMs;
        private double _lastToggleMs;
        private double _lastHardwareShortcutMs;
        private bool _pendingDesiredState;
        private bool _hasPendingDesired;
        private double _pendingDesiredUntilMs;
        private bool? _preShortcutPtpState;

        public TouchpadTransitionTracker(Func<double> nowMs)
        {
            _nowMs = nowMs ?? throw new ArgumentNullException(nameof(nowMs));
        }

        public bool IsInToggleEchoWindow() => _nowMs() < _toggleEchoUntilMs;

        public bool IsRecentHardwareShortcut()
        {
            double now = _nowMs();
            return _lastHardwareShortcutMs > 0 && (now - _lastHardwareShortcutMs) < HardwareShortcutCorrelationMs;
        }

        public bool HasActivePendingDesired() => _hasPendingDesired && _nowMs() < _pendingDesiredUntilMs;

        public void RecordHardwareShortcutKeyDown(bool? previousPtpState)
        {
            _lastHardwareShortcutMs = _nowMs();
            _preShortcutPtpState = previousPtpState;
            _hasPendingDesired = false;
        }

        public void RecordHardwareShortcutKeyUp()
        {
            _lastHardwareShortcutMs = _nowMs();
            _hasPendingDesired = false;
        }

        public bool? ConsumePreShortcutPtpState()
        {
            bool? state = _preShortcutPtpState;
            _preShortcutPtpState = null;
            return state;
        }

        public void RecordExplicitSet(bool enable, bool shortcutDispatched)
        {
            double now = _nowMs();
            RecordAppliedState(now, enable);
            if (shortcutDispatched)
            {
                SetPendingDesired(now, enable);
            }
            else
            {
                _hasPendingDesired = false;
            }
        }

        public HardwareTouchpadAction EvaluateHardwareStateChange(bool enable, bool? currentPtpState)
        {
            double now = _nowMs();
            if (_hasLastAppliedState && _lastAppliedState == enable && now < _sameStateEchoUntilMs)
            {
                return HardwareTouchpadAction.IgnoreSameStateEcho;
            }

            RecordAppliedState(now, enable);

            if (_lastHardwareShortcutMs > 0 && (now - _lastHardwareShortcutMs) < HardwareShortcutCorrelationMs)
            {
                SetPendingDesired(now, enable);
                return HardwareTouchpadAction.ApplyWithoutShortcut;
            }

            if (currentPtpState.HasValue && currentPtpState.Value != enable)
            {
                SetPendingDesired(now, enable);
                return HardwareTouchpadAction.ApplyWithShortcut;
            }

            _hasPendingDesired = false;
            return HardwareTouchpadAction.ApplyWithoutShortcut;
        }

        public bool CanToggleFromHotkey()
        {
            double now = _nowMs();
            if (_lastHardwareShortcutMs > 0 && (now - _lastHardwareShortcutMs) < HardwareShortcutCorrelationMs)
            {
                return false;
            }
            if (now < _toggleEchoUntilMs)
            {
                return false;
            }
            return _lastToggleMs <= 0 || (now - _lastToggleMs) >= ToggleDebounceMs;
        }

        public bool ResolveState(bool? rawState, Func<bool> fallbackReader)
        {
            if (_hasPendingDesired)
            {
                double now = _nowMs();
                if ((rawState.HasValue && rawState.Value == _pendingDesiredState) || now >= _pendingDesiredUntilMs)
                {
                    _hasPendingDesired = false;
                }
                else
                {
                    return _pendingDesiredState;
                }
            }

            return rawState ?? fallbackReader();
        }

        public void RecordExternalSync(bool state)
        {
            double now = _nowMs();
            _hasPendingDesired = false;
            _lastAppliedState = state;
            _hasLastAppliedState = true;
            _sameStateEchoUntilMs = now + SameStateEchoSuppressMs;
        }

        private void RecordAppliedState(double now, bool enable)
        {
            _lastAppliedState = enable;
            _hasLastAppliedState = true;
            _sameStateEchoUntilMs = now + SameStateEchoSuppressMs;
            _toggleEchoUntilMs = now + ToggleEchoSuppressMs;
            _lastToggleMs = now;
        }

        private void SetPendingDesired(double now, bool enable)
        {
            _pendingDesiredState = enable;
            _hasPendingDesired = true;
            _pendingDesiredUntilMs = now + PendingDesiredMs;
        }
    }
}
