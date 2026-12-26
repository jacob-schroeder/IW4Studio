using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace IW4.Studio.Desktop.Views;

internal sealed partial class WalkWeaponPickerWindow : Window
{
    private readonly IReadOnlyList<string> _weapons;
    private readonly Func<string?, CancellationToken, Task> _equip;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _equipping;
    private bool _closed;

    internal WalkWeaponPickerWindow(
        IReadOnlyList<string> weapons,
        string? selected,
        Func<string?, CancellationToken, Task> equip)
    {
        ArgumentNullException.ThrowIfNull(weapons);
        ArgumentNullException.ThrowIfNull(equip);

        _equip = equip;
        _weapons = weapons;
        InitializeComponent();
        Icon = AppIcon.Create();
        CurrentWeapon.Text = $"Equipped - {selected ?? "Unarmed"}";
        UpdateWeapons(selected);
        Opened += (_, _) => SearchBox.Focus();
        Closed += (_, _) =>
        {
            _closed = true;
            _lifetime.Cancel();
            if (!_equipping)
                _lifetime.Dispose();
        };
    }

    private void UpdateWeapons(string? preferred)
    {
        string query = SearchBox.Text?.Trim() ?? string.Empty;
        string[] matches = _weapons
            .Where(name => name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        WeaponList.ItemsSource = matches;
        WeaponList.SelectedItem = matches.FirstOrDefault(
            name => string.Equals(name, preferred, StringComparison.OrdinalIgnoreCase))
            ?? matches.FirstOrDefault();

        EmptyMessage.Text = _weapons.Count == 0
            ? "No weapons are loaded. Load the map and its weapon dependencies to equip a weapon."
            : "No weapons match the search.";
        EmptyMessage.IsVisible = matches.Length == 0;
        EquipButton.IsEnabled = matches.Length > 0 && !_equipping;
    }

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e) =>
        UpdateWeapons(WeaponList.SelectedItem as string);

    private void WeaponList_SelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        EquipButton.IsEnabled = WeaponList.SelectedItem is string && !_equipping;

    private void Selection_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        _ = EquipSelectedAsync();
    }

    private void WeaponList_DoubleTapped(object? sender, TappedEventArgs e) =>
        _ = EquipSelectedAsync();

    private void EquipButton_Click(object? sender, RoutedEventArgs e) =>
        _ = EquipSelectedAsync();

    private void UnarmedButton_Click(object? sender, RoutedEventArgs e) =>
        _ = EquipAsync(null);

    private void CancelButton_Click(object? sender, RoutedEventArgs e) => Close();

    private Task EquipSelectedAsync() =>
        WeaponList.SelectedItem is string name ? EquipAsync(name) : Task.CompletedTask;

    private async Task EquipAsync(string? name)
    {
        if (_equipping || _closed)
            return;

        _equipping = true;
        SearchBox.IsEnabled = WeaponList.IsEnabled = UnarmedButton.IsEnabled = false;
        EquipButton.IsEnabled = false;
        Status.Text = name is null ? "Unequipping weapon" : $"Equipping {name}";
        Status.IsVisible = Progress.IsVisible = true;

        try
        {
            await _equip(name, _lifetime.Token);
            if (!_closed)
                Close();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error)
        {
            if (!_closed)
                Status.Text = $"Could not {(name is null ? "unequip" : "equip")} weapon: {error.Message}";
        }
        finally
        {
            _equipping = false;
            if (_closed)
            {
                _lifetime.Dispose();
            }
            else
            {
                SearchBox.IsEnabled = WeaponList.IsEnabled = UnarmedButton.IsEnabled = true;
                EquipButton.IsEnabled = WeaponList.SelectedItem is string;
                Progress.IsVisible = false;
            }
        }
    }
}
