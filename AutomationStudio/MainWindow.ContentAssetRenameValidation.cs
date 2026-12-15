using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using AutomationStudioWpf.Services;
using WpfBinding = System.Windows.Data.Binding;
using WpfBindingMode = System.Windows.Data.BindingMode;
using WpfBindingOperations = System.Windows.Data.BindingOperations;
using WpfBorder = System.Windows.Controls.Border;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfKeyboard = System.Windows.Input.Keyboard;
using WpfKeyboardFocusChangedEventArgs = System.Windows.Input.KeyboardFocusChangedEventArgs;
using WpfKeyboardFocusChangedEventHandler = System.Windows.Input.KeyboardFocusChangedEventHandler;
using WpfKey = System.Windows.Input.Key;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfKeyEventHandler = System.Windows.Input.KeyEventHandler;
using WpfMouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using WpfMouseButtonEventHandler = System.Windows.Input.MouseButtonEventHandler;
using WpfPopup = System.Windows.Controls.Primitives.Popup;
using WpfPlacementMode = System.Windows.Controls.Primitives.PlacementMode;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;
using WpfTextBlock = System.Windows.Controls.TextBlock;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfTextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;
using WpfTextChangedEventArgs = System.Windows.Controls.TextChangedEventArgs;
using WpfTextChangedEventHandler = System.Windows.Controls.TextChangedEventHandler;
using WpfUpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private static readonly WpfSolidColorBrush ContentRenameBackgroundBrush = FrozenRenameBrush(0xF6, 0xFA, 0xFF);
    private static readonly WpfSolidColorBrush ContentRenameTextBrush = FrozenRenameBrush(0x05, 0x0A, 0x12);
    private static readonly WpfSolidColorBrush ContentRenameCaretBrush = FrozenRenameBrush(0x00, 0x00, 0x00);
    private static readonly WpfSolidColorBrush ContentRenameBorderBrush = FrozenRenameBrush(0x1F, 0x6F, 0xEB);
    private static readonly WpfSolidColorBrush ContentRenameSelectionBrush = FrozenRenameBrush(0x2D, 0x6C, 0xDF);
    private static readonly WpfSolidColorBrush ContentRenameErrorBorderBrush = FrozenRenameBrush(0xFF, 0x2F, 0x2F);

    private bool _contentAssetRenameValidationInstalled;
    private readonly Dictionary<WpfTextBox, WpfPopup> _contentRenameErrorPopups = [];
    private readonly Dictionary<WpfTextBox, WpfBrush?> _contentRenameOriginalBorderBrushes = [];

    private void InstallContentAssetRenameValidation()
    {
        if (_contentAssetRenameValidationInstalled)
            return;

        _contentAssetRenameValidationInstalled = true;

        AddHandler(FrameworkElement.LoadedEvent, new RoutedEventHandler(ContentAssetRenameTextBox_Loaded), true);
        AddHandler(WpfTextBoxBase.TextChangedEvent, new WpfTextChangedEventHandler(ContentAssetRenameTextBox_TextChangedValidated), true);
        AddHandler(UIElement.PreviewKeyDownEvent, new WpfKeyEventHandler(ContentAssetRenameTextBox_PreviewKeyDownValidated), true);
        AddHandler(WpfKeyboard.PreviewLostKeyboardFocusEvent, new WpfKeyboardFocusChangedEventHandler(ContentAssetRenameTextBox_PreviewLostKeyboardFocusValidated), true);
        PreviewMouseDown += ContentAssetRenameValidation_WindowPreviewMouseDown;

        foreach (var textBox in EnumerateVisualDescendants<WpfTextBox>(this))
            ConfigureContentAssetRenameTextBox(textBox);
    }

    private void DetachContentAssetRenameValidation()
    {
        if (!_contentAssetRenameValidationInstalled)
            return;

        RemoveHandler(FrameworkElement.LoadedEvent, new RoutedEventHandler(ContentAssetRenameTextBox_Loaded));
        RemoveHandler(WpfTextBoxBase.TextChangedEvent, new WpfTextChangedEventHandler(ContentAssetRenameTextBox_TextChangedValidated));
        RemoveHandler(UIElement.PreviewKeyDownEvent, new WpfKeyEventHandler(ContentAssetRenameTextBox_PreviewKeyDownValidated));
        RemoveHandler(WpfKeyboard.PreviewLostKeyboardFocusEvent, new WpfKeyboardFocusChangedEventHandler(ContentAssetRenameTextBox_PreviewLostKeyboardFocusValidated));
        PreviewMouseDown -= ContentAssetRenameValidation_WindowPreviewMouseDown;
        foreach (var popup in _contentRenameErrorPopups.Values)
            popup.IsOpen = false;
        _contentRenameErrorPopups.Clear();
        _contentRenameOriginalBorderBrushes.Clear();
        _contentAssetRenameValidationInstalled = false;
    }

    private void ContentAssetRenameTextBox_Loaded(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is WpfTextBox textBox)
            ConfigureContentAssetRenameTextBox(textBox);
    }

    private void ConfigureContentAssetRenameTextBox(WpfTextBox textBox)
    {
        if (textBox.DataContext is not ContentAssetViewModel)
            return;

        var binding = WpfBindingOperations.GetBinding(textBox, WpfTextBox.TextProperty);
        if (binding?.Path.Path != nameof(ContentAssetViewModel.RenameText))
        {
            textBox.SetBinding(WpfTextBox.TextProperty, new WpfBinding(nameof(ContentAssetViewModel.RenameText))
            {
                Mode = WpfBindingMode.TwoWay,
                UpdateSourceTrigger = WpfUpdateSourceTrigger.PropertyChanged,
            });
        }

        if (!_contentRenameOriginalBorderBrushes.ContainsKey(textBox))
            _contentRenameOriginalBorderBrushes[textBox] = textBox.BorderBrush;

        ApplyContentAssetRenameTextBoxVisual(textBox);
        textBox.Unloaded -= ContentAssetRenameTextBox_Unloaded;
        textBox.Unloaded += ContentAssetRenameTextBox_Unloaded;
        UpdateContentAssetRenameErrorVisual(textBox);
    }

    private void ContentAssetRenameTextBox_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfTextBox textBox)
            return;

        if (_contentRenameErrorPopups.Remove(textBox, out var popup))
            popup.IsOpen = false;
        _contentRenameOriginalBorderBrushes.Remove(textBox);
    }

    private void ContentAssetRenameTextBox_TextChangedValidated(object sender, WpfTextChangedEventArgs e)
    {
        if (e.OriginalSource is not WpfTextBox { DataContext: ContentAssetViewModel item } textBox || !item.IsEditing)
            return;

        ConfigureContentAssetRenameTextBox(textBox);
        ValidateContentAssetRenameInput(item, textBox.Text, showEmptyError: false);
        UpdateContentAssetRenameErrorVisual(textBox);
    }

    private void ContentAssetRenameTextBox_PreviewKeyDownValidated(object sender, WpfKeyEventArgs e)
    {
        if (e.OriginalSource is not WpfTextBox { DataContext: ContentAssetViewModel item } textBox || !item.IsEditing)
            return;

        if (e.Key == WpfKey.Enter)
        {
            TryCommitContentAssetRenameValidated(item, textBox, keepFocusOnError: true);
            e.Handled = true;
        }
        else if (e.Key == WpfKey.Escape)
        {
            CancelContentAssetRenameValidated(item, textBox);
            e.Handled = true;
        }
    }

    private void ContentAssetRenameTextBox_PreviewLostKeyboardFocusValidated(object sender, WpfKeyboardFocusChangedEventArgs e)
    {
        if (e.OriginalSource is not WpfTextBox { DataContext: ContentAssetViewModel item } textBox || !item.IsEditing)
            return;

        if (TryCommitContentAssetRenameValidated(item, textBox, keepFocusOnError: true))
            return;

        e.Handled = true;
    }

    private void ContentAssetRenameValidation_WindowPreviewMouseDown(object sender, WpfMouseButtonEventArgs e)
    {
        if (WpfKeyboard.FocusedElement is not WpfTextBox { DataContext: ContentAssetViewModel item } textBox || !item.IsEditing)
            return;

        if (e.OriginalSource is DependencyObject source && IsVisualAncestor(textBox, source))
            return;

        if (TryCommitContentAssetRenameValidated(item, textBox, keepFocusOnError: true))
            return;

        e.Handled = true;
    }

    private bool TryCommitContentAssetRenameValidated(ContentAssetViewModel item, WpfTextBox? textBox, bool keepFocusOnError)
    {
        if (_isCommittingContentAssetRename)
            return false;

        _isCommittingContentAssetRename = true;
        try
        {
            string newName = ((textBox?.Text ?? item.RenameText) ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(newName))
            {
                item.RenameError = string.Empty;
                item.IsEditing = false;
                RefreshContentBrowserViews();
                SetStatus("名称不能为空，已保留原名称。");
                return true;
            }

            if (!ValidateContentAssetRenameInput(item, newName, showEmptyError: true))
            {
                SetStatus(item.RenameError);
                if (textBox is not null)
                {
                    UpdateContentAssetRenameErrorVisual(textBox);
                    if (keepFocusOnError)
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            textBox.Focus();
                            textBox.CaretIndex = textBox.Text.Length;
                        }), System.Windows.Threading.DispatcherPriority.Input);
                    }
                }
                return false;
            }

            item.RenameError = string.Empty;

            if (!string.Equals(item.Name, newName, StringComparison.Ordinal))
            {
                item.Name = newName;
                item.IsDirty = true;
                CheckpointWorkspace();
                RefreshRecentItems();
                SetStatus($"已重命名资产：{newName}");
            }

            item.IsEditing = false;
            item.RenameText = item.Name;
            if (textBox is not null)
                UpdateContentAssetRenameErrorVisual(textBox);
            RefreshContentBrowserViews();
            return true;
        }
        finally
        {
            _isCommittingContentAssetRename = false;
        }
    }

    private bool ValidateContentAssetRenameInput(ContentAssetViewModel item, string? text, bool showEmptyError)
    {
        string candidate = (text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(candidate))
        {
            item.RenameError = showEmptyError ? "名称不能为空。" : string.Empty;
            return false;
        }

        if (HasSameLevelContentName(candidate, item.ParentFolderId, item))
        {
            item.RenameError = "同层级已存在同名资产。";
            return false;
        }

        item.RenameError = string.Empty;
        return true;
    }

    private void CancelContentAssetRenameValidated(ContentAssetViewModel item, WpfTextBox textBox)
    {
        item.RenameError = string.Empty;
        item.RenameText = item.Name;
        item.IsEditing = false;
        textBox.Text = item.Name;
        UpdateContentAssetRenameErrorVisual(textBox);
    }

    private void UpdateContentAssetRenameErrorVisual(WpfTextBox textBox)
    {
        if (textBox.DataContext is not ContentAssetViewModel item)
            return;

        ApplyContentAssetRenameTextBoxVisual(textBox);
        bool hasError = item.IsEditing && item.HasRenameError;
        if (hasError)
        {
            textBox.BorderBrush = ContentRenameErrorBorderBrush;
            textBox.BorderThickness = new Thickness(2);
            textBox.ToolTip = item.RenameError;
            ShowContentAssetRenameErrorPopup(textBox, item.RenameError);
            return;
        }

        textBox.BorderBrush = ContentRenameBorderBrush;
        textBox.BorderThickness = new Thickness(2);
        textBox.ToolTip = null;
        HideContentAssetRenameErrorPopup(textBox);
    }

    private static void ApplyContentAssetRenameTextBoxVisual(WpfTextBox textBox)
    {
        textBox.Background = ContentRenameBackgroundBrush;
        textBox.Foreground = ContentRenameTextBrush;
        textBox.CaretBrush = ContentRenameCaretBrush;
        textBox.SelectionBrush = ContentRenameSelectionBrush;
        textBox.SelectionOpacity = 0.45;
        textBox.FontWeight = FontWeights.SemiBold;
        textBox.BorderBrush = ContentRenameBorderBrush;
        textBox.BorderThickness = new Thickness(2);
    }

    private void ShowContentAssetRenameErrorPopup(WpfTextBox textBox, string message)
    {
        if (!_contentRenameErrorPopups.TryGetValue(textBox, out var popup))
        {
            var text = new WpfTextBlock
            {
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 120, 120)),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11,
                MaxWidth = 220,
            };

            popup = new WpfPopup
            {
                PlacementTarget = textBox,
                Placement = WpfPlacementMode.Bottom,
                AllowsTransparency = true,
                StaysOpen = true,
                IsHitTestVisible = false,
                Child = new WpfBorder
                {
                    Background = new WpfSolidColorBrush(WpfColor.FromRgb(39, 24, 26)),
                    BorderBrush = ContentRenameErrorBorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 3, 6, 3),
                    Margin = new Thickness(0, 2, 0, 0),
                    Child = text,
                },
            };
            _contentRenameErrorPopups[textBox] = popup;
        }

        if (popup.Child is WpfBorder { Child: WpfTextBlock textBlock })
            textBlock.Text = message;
        popup.IsOpen = textBox.IsVisible && textBox.IsKeyboardFocusWithin;
    }

    private void HideContentAssetRenameErrorPopup(WpfTextBox textBox)
    {
        if (_contentRenameErrorPopups.TryGetValue(textBox, out var popup))
            popup.IsOpen = false;
    }

    private static WpfSolidColorBrush FrozenRenameBrush(byte r, byte g, byte b)
    {
        var brush = new WpfSolidColorBrush(WpfColor.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
