using System.Windows;
using System.Windows.Controls;
using ZapretControl.App.ViewModels;

namespace ZapretControl.App.Views;

public partial class ServiceCenterView : UserControl
{
    public ServiceCenterView()
    {
        InitializeComponent();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;
    private Window? Owner => Window.GetWindow(this);

    private void CheckStatus_Click(object sender, RoutedEventArgs e) => Vm?.CheckServiceStatus();

    private async void InstallService_Click(object sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        var answer = MessageBox.Show(Owner,
            $"Установить службу Windows zapret для выбранного способа «{Vm.SelectedDisplayName}»?\n\n" +
            "Текущее подключение будет остановлено, службы zapret/WinDivert пересозданы. Служба будет автоматически запускаться вместе с Windows.",
            "Установка службы zapret", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes) await Vm.InstallSelectedAsServiceAsync();
    }

    private async void RemoveServices_Click(object sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        var answer = MessageBox.Show(Owner,
            "Остановить и удалить службы zapret, WinDivert, WinDivert14 и завершить процессы winws/winws2?\n\n" +
            "Это освободит драйвер для обновлений. Текущее подключение будет отключено.",
            "Удалить службы", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;
        await Vm.RemoveServicesAsync();
        Vm.RefreshManagementState();
    }

    private void GameFilterMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag }) Vm?.ApplyGameFilterMode(tag);
    }

    private void SaveGameRanges_Click(object sender, RoutedEventArgs e) => Vm?.SaveGameFilterRanges();

    private void YoutubeWsMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag }) Vm?.SetYoutubeWsMode(tag);
    }

    private void ToggleAutoUpdate_Click(object sender, RoutedEventArgs e) => Vm?.ToggleAutoUpdate();

    private async void CheckUpdatesNow_Click(object sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.CheckForUpdatesAsync(false);
    }

    private async void IpsetMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Vm != null) await Vm.SetIpsetModeAsync(tag);
    }

    private async void UpdateIpset_Click(object sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.UpdateIpsetAsync();
    }

    private void FakeTarget_Click(object sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        Vm.ReplaceGameFake = sender is FrameworkElement { Tag: "game" };
    }

    private void ApplyFake_Click(object sender, RoutedEventArgs e) => Vm?.ApplyFakeReplacement();

    private async void CheckHosts_Click(object sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.CheckHostsAsync();
    }

    private void OpenDownloadedHosts_Click(object sender, RoutedEventArgs e) => Vm?.OpenDownloadedHosts();
    private void OpenSystemHosts_Click(object sender, RoutedEventArgs e) => Vm?.OpenSystemHosts();

    private async void RunDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.RunDiagnosticsAsync();
    }

    private void OpenTests_Click(object sender, RoutedEventArgs e) => Vm?.RequestOpenTestPage();

    private void RunConfigTests_Click(object sender, RoutedEventArgs e) => Vm?.LaunchConfigurationTests();

    private async void ClearDiscordCache_Click(object sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        var answer = MessageBox.Show(Owner,
            "Закрыть Discord (Stable, PTB, Canary, Development), если он запущен, и очистить папки Cache, Code Cache и GPUCache?\n\nИстория переписок и настройки аккаунта не удаляются.",
            "Очистка кэша Discord", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer == MessageBoxResult.Yes) await Vm.ClearDiscordCacheAsync();
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Vm?.RaiseExitRequested();
}
