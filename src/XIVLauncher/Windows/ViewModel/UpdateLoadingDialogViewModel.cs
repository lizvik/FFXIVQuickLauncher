using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using CheapLoc;
using XIVLauncher.Common.Util;

namespace XIVLauncher.Windows.ViewModel
{
    class UpdateLoadingDialogViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        private string updateCheckLoc;
        private bool isIndeterminate = true;
        private double progressValue;
        private string progressDetailText;
        private Visibility progressDetailVisibility = Visibility.Collapsed;

        public UpdateLoadingDialogViewModel()
        {
            SetupLoc();
        }

        public void SetupLoc()
        {
            UpdateCheckLoc = Loc.Localize("UpdateCheckMsg", "Checking for updates...");
            AutoLoginHintLoc = Loc.Localize("AutoLoginHint", "Hold the shift key to change settings!");
            ResetUidCacheHintLoc = Loc.Localize("ResetUidCacheHint", "Hold the control key to reset UID cache!");
        }

        public void ApplyProgress(Updates.UpdateProgress progress)
        {
            if (!string.IsNullOrWhiteSpace(progress.StatusText))
                UpdateCheckLoc = progress.StatusText;

            if (progress.Percentage.HasValue)
            {
                IsIndeterminate = false;
                ProgressValue = progress.Percentage.Value;
            }
            else
            {
                IsIndeterminate = true;
            }

            ProgressDetailText = FormatDetail(progress);
            ProgressDetailVisibility = string.IsNullOrEmpty(ProgressDetailText) ? Visibility.Collapsed : Visibility.Visible;
        }

        private static string FormatDetail(Updates.UpdateProgress progress)
        {
            var speedSuffix = progress.BytesPerSecond is > 0
                ? $" · {MathHelpers.BytesToString(progress.BytesPerSecond.Value)}/s"
                : string.Empty;

            if (progress.TotalBytes is > 0 && progress.Percentage.HasValue)
            {
                return $"{progress.Percentage.Value}% ({MathHelpers.BytesToString(progress.DownloadedBytes)} / {MathHelpers.BytesToString(progress.TotalBytes.Value)}{speedSuffix})";
            }

            if (progress.DownloadedBytes > 0)
            {
                return $"已下载 {MathHelpers.BytesToString(progress.DownloadedBytes)}{speedSuffix}";
            }

            if (progress.Percentage.HasValue)
            {
                return $"{progress.Percentage.Value}%";
            }

            return string.Empty;
        }

        public string UpdateCheckLoc
        {
            get => updateCheckLoc;
            private set
            {
                if (updateCheckLoc == value) return;
                updateCheckLoc = value;
                OnPropertyChanged();
            }
        }

        public bool IsIndeterminate
        {
            get => isIndeterminate;
            private set
            {
                if (isIndeterminate == value) return;
                isIndeterminate = value;
                OnPropertyChanged();
            }
        }

        public double ProgressValue
        {
            get => progressValue;
            private set
            {
                if (progressValue == value) return;
                progressValue = value;
                OnPropertyChanged();
            }
        }

        public string ProgressDetailText
        {
            get => progressDetailText;
            private set
            {
                if (progressDetailText == value) return;
                progressDetailText = value;
                OnPropertyChanged();
            }
        }

        public Visibility ProgressDetailVisibility
        {
            get => progressDetailVisibility;
            private set
            {
                if (progressDetailVisibility == value) return;
                progressDetailVisibility = value;
                OnPropertyChanged();
            }
        }

        public string AutoLoginHintLoc { get; private set; }
        public string ResetUidCacheHintLoc { get; private set; }

        private void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
