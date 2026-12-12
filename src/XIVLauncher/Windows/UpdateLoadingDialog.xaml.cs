using System.Windows;
using System.Windows.Input;
using XIVLauncher.Windows.ViewModel;

namespace XIVLauncher.Windows
{
    /// <summary>
    /// Interaction logic for OtpInputDialog.xaml
    /// </summary>
    public partial class UpdateLoadingDialog : Window
    {
        private readonly UpdateLoadingDialogViewModel _viewModel;

        public UpdateLoadingDialog()
        {
            InitializeComponent();

            AutoLoginDisclaimer.Visibility = App.Settings.AutologinEnabled ? Visibility.Visible : Visibility.Collapsed;
            ResetUidCacheDisclaimer.Visibility = App.Settings.UniqueIdCacheEnabled ? Visibility.Visible : Visibility.Collapsed;

            _viewModel = new UpdateLoadingDialogViewModel();
            this.DataContext = _viewModel;

            MouseMove += UpdateLoadingDialog_OnMouseMove;
        }

        internal void UpdateProgress(Updates.UpdateProgress progress)
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                return;

            Dispatcher.BeginInvoke(() => _viewModel.ApplyProgress(progress));
        }

        private void UpdateLoadingDialog_OnMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
                DragMove();
        }
    }
}
