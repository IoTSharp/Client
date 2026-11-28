using IoTSharp.Client.ViewModels;

namespace IoTSharp.Client;

public partial class MainPage : ContentPage
{
    public MainPage(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }

    /// <summary>根据当前窗口宽度在并排和纵向布局之间切换。</summary>
    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);

        var showDeviceColumns = width >= 900;
        DeviceWorkspace.ColumnSpacing = showDeviceColumns ? 18 : 0;
        DeviceWorkspace.RowSpacing = showDeviceColumns ? 0 : 18;
        DeviceListColumn.Width = showDeviceColumns ? new GridLength(360) : GridLength.Star;
        DeviceDetailColumn.Width = showDeviceColumns ? GridLength.Star : new GridLength(0);
        Grid.SetColumn(DeviceDetailPanel, showDeviceColumns ? 1 : 0);
        Grid.SetRow(DeviceDetailPanel, showDeviceColumns ? 0 : 1);
        DeviceList.HeightRequest = showDeviceColumns ? 520 : 250;

        var showDataColumns = width >= 1180;
        DeviceData.ColumnSpacing = showDataColumns ? 18 : 0;
        DeviceData.RowSpacing = showDataColumns ? 0 : 18;
        LatestTelemetryColumn.Width = showDataColumns ? GridLength.Star : new GridLength(0);
        Grid.SetColumn(LatestTelemetryPanel, showDataColumns ? 1 : 0);
        Grid.SetRow(LatestTelemetryPanel, showDataColumns ? 0 : 1);
    }

    /// <summary>缩放整幅验证码，滑块仍按原图坐标提交。</summary>
    private void OnCaptchaSizeChanged(object? sender, EventArgs e)
    {
        if (CaptchaFrame.Width <= 0 || CaptchaCanvas.WidthRequest <= 0 || CaptchaCanvas.HeightRequest <= 0)
        {
            return;
        }

        var scale = Math.Min(1, CaptchaFrame.Width / CaptchaCanvas.WidthRequest);
        CaptchaViewport.WidthRequest = CaptchaCanvas.WidthRequest * scale;
        CaptchaViewport.HeightRequest = CaptchaCanvas.HeightRequest * scale;
        CaptchaCanvas.Scale = scale;
    }
}
