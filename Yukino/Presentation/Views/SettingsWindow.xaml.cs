using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Yukino.Presentation.ViewModels;

namespace Yukino.Presentation.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (DataContext is SettingsViewModel vm)
            {
                vm.Reload();
                ApiKeyBox.Password = vm.ApiKey;
            }
        };
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        try
        {
            if (HasValidationError(this))
                throw new ArgumentException("请检查数值输入，整数项不能填写小数或文字。");
            vm.ApiKey = ApiKeyBox.Password;
            vm.Apply();
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "设置未保存", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// 数值框输入：中文输入法会把小数点打成全角「。」，double/int 解析失败后就表现为「输不进小数」。
    /// 这里把全角符号换成半角再写入，其它非法字符直接拦掉。
    /// </summary>
    private void NumberBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        var normalized = NormalizeNumberInput(e.Text);
        if (normalized == e.Text)
        {
            e.Handled = !IsAllNumberChars(normalized);
            return;
        }
        if (sender is TextBox box && IsAllNumberChars(normalized))
        {
            var caret = box.SelectionStart;
            box.SelectedText = normalized;
            box.SelectionStart = caret + normalized.Length;
            box.SelectionLength = 0;
        }
        e.Handled = true;
    }

    private static string NormalizeNumberInput(string text) =>
        text.Replace('。', '.').Replace('．', '.').Replace('－', '-').Replace('−', '-');

    private static bool IsAllNumberChars(string text)
    {
        foreach (var ch in text)
            if (!char.IsDigit(ch) && ch != '.' && ch != '-') return false;
        return true;
    }

    private static bool HasValidationError(DependencyObject node)
    {
        if (node is TextBox box) box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (Validation.GetHasError(node)) return true;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (HasValidationError(VisualTreeHelper.GetChild(node, i))) return true;
        return false;
    }

    // 无边框窗：拖动 / 关闭
    private void Root_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (IsInteractive(e.OriginalSource as DependencyObject)) return;
        DragMove();
    }

    private static bool IsInteractive(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is ButtonBase or TextBox or PasswordBox or ScrollBar) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
