using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using XIVLauncher.Common.Game;

namespace XIVLauncher.Windows;

public sealed class SdoQrLoginWindow : Window
{
    private readonly Image image = new() { Width = 220, Height = 220, Margin = new Thickness(12) };

    public SdoQrLoginWindow(Window owner)
    {
        Owner = owner;
        Title = "盛趣扫码登录";
        Width = 300;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "请使用叨鱼扫描二维码并确认登录", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(image);
        var cancel = new Button { Content = "取消", Margin = new Thickness(12), IsCancel = true };
        cancel.Click += (_, _) => Close();
        panel.Children.Add(cancel);
        Content = panel;
    }

    public async Task<SdoSession> Authenticate(SdoLoginClient client, bool fastLogin, CancellationToken token)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        Closed += (_, _) => cancellation.Cancel();
        Show();
        try
        {
            return await client.QrLogin(fastLogin, bytes => Dispatcher.Invoke(() =>
            {
                using var stream = new MemoryStream(bytes);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                image.Source = bitmap;
            }), cancellation.Token);
        }
        finally { Close(); }
    }
}
