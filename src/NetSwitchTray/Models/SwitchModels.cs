using System;

namespace NetSwitchTray.Models
{
    public enum SwitchAction
    {
        ToMobile,
        ToTelecom,
        EnableBoth
    }

    public enum SwitchOutcomeKind
    {
        Succeeded,
        NoOpAlreadyInTargetState,
        FailedTargetNotReady,
        RolledBackAfterTargetFailure,
        FailedRollbackAlsoFailed,
        PausedUnconfirmedCommand,
        RejectedBusyOrPaused,
        FailedError
    }

    public sealed class SwitchProgress
    {
        public bool IsBusy { get; private set; }
        public SwitchAction? ActiveAction { get; private set; }
        public string StatusMessage { get; private set; }
        public bool IsScheduled { get; private set; }

        public SwitchProgress(bool isBusy, SwitchAction? activeAction, string statusMessage, bool isScheduled = false)
        {
            IsBusy = isBusy;
            ActiveAction = activeAction;
            StatusMessage = statusMessage ?? string.Empty;
            IsScheduled = isScheduled;
        }

        public static SwitchProgress Idle
        {
            get { return new SwitchProgress(false, null, string.Empty, false); }
        }
    }

    public sealed class SwitchPauseState
    {
        public bool IsPaused { get; private set; }
        public string AdapterName { get; private set; }
        public string OperationDescription { get; private set; }
        public string Reason { get; private set; }
        public DateTime? PausedAt { get; private set; }
        public bool HasPendingOsCall { get; private set; }

        public SwitchPauseState(
            bool isPaused,
            string adapterName,
            string operationDescription,
            string reason,
            DateTime? pausedAt,
            bool hasPendingOsCall)
        {
            IsPaused = isPaused;
            AdapterName = adapterName;
            OperationDescription = operationDescription;
            Reason = reason;
            PausedAt = pausedAt;
            HasPendingOsCall = hasPendingOsCall;
        }

        public static SwitchPauseState None
        {
            get { return new SwitchPauseState(false, null, null, null, null, false); }
        }
    }

    public sealed class SwitchResult
    {
        public SwitchOutcomeKind Kind { get; private set; }
        public string Message { get; private set; }
        public NetworkSnapshot LatestSnapshot { get; private set; }
        public SwitchPauseState PauseState { get; private set; }

        public SwitchResult(
            SwitchOutcomeKind kind,
            string message,
            NetworkSnapshot latestSnapshot,
            SwitchPauseState pauseState)
        {
            Kind = kind;
            Message = message;
            LatestSnapshot = latestSnapshot;
            PauseState = pauseState;
        }

        public bool IsSuccess
        {
            get
            {
                return Kind == SwitchOutcomeKind.Succeeded ||
                       Kind == SwitchOutcomeKind.NoOpAlreadyInTargetState;
            }
        }
    }

    public sealed class ResumeCheckResult
    {
        public bool Resumed { get; private set; }
        public string Message { get; private set; }
        public NetworkSnapshot Snapshot { get; private set; }

        public ResumeCheckResult(bool resumed, string message, NetworkSnapshot snapshot)
        {
            Resumed = resumed;
            Message = message;
            Snapshot = snapshot;
        }
    }

    /// <summary>
    /// 严格计算三个切换按钮的启用/置灰状态。
    /// </summary>
    public sealed class ButtonStates
    {
        public bool CanSwitchToMobile { get; private set; }
        public bool CanSwitchToTelecom { get; private set; }
        public bool CanEnableBoth { get; private set; }

        public ButtonStates(bool canSwitchToMobile, bool canSwitchToTelecom, bool canEnableBoth)
        {
            CanSwitchToMobile = canSwitchToMobile;
            CanSwitchToTelecom = canSwitchToTelecom;
            CanEnableBoth = canEnableBoth;
        }

        public static ButtonStates Compute(NetworkSnapshot snapshot, bool isBusy, bool isPaused)
        {
            if (isBusy || isPaused)
            {
                return new ButtonStates(false, false, false);
            }

            bool telecomExists = snapshot.Telecom.Exists;
            bool mobileExists = snapshot.Mobile.Exists;

            switch (snapshot.Mode)
            {
                case NetworkMode.MobileOnly:
                    return new ButtonStates(
                        canSwitchToMobile: false,
                        canSwitchToTelecom: telecomExists,
                        canEnableBoth: telecomExists && mobileExists);

                case NetworkMode.TelecomOnly:
                    return new ButtonStates(
                        canSwitchToMobile: mobileExists,
                        canSwitchToTelecom: false,
                        canEnableBoth: telecomExists && mobileExists);

                case NetworkMode.BothEnabled:
                    return new ButtonStates(
                        canSwitchToMobile: mobileExists,
                        canSwitchToTelecom: telecomExists,
                        canEnableBoth: false);

                case NetworkMode.NoneEnabled:
                    return new ButtonStates(
                        canSwitchToMobile: mobileExists,
                        canSwitchToTelecom: telecomExists,
                        canEnableBoth: telecomExists && mobileExists);

                default:
                    return new ButtonStates(false, false, false);
            }
        }
    }
}
