using System.Windows.Controls;
using System.Windows.Input;

namespace Explorer.Common.Wpf;

public static class FocusedInput
{
    /// <summary>
    /// 入力中の値を確定する。フォーカスを外したときに反映される入力欄は、ショートカットキーで実行しただけでは
    /// 入力したばかりの値が使われないため、実行の前に呼ぶ。
    /// </summary>
    public static void Commit() =>
        (Keyboard.FocusedElement as TextBox)?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
}
