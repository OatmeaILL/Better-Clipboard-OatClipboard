using System.Windows;
using System.Windows.Controls;
using OatClipboard.Core;

namespace OatClipboard.UI;

/// <summary>
/// 按条目类型挑模板。文本条目不需要缩略图区，用更轻的模板实例化，
/// 切页时重建十几个容器的开销能降一半以上。
/// </summary>
public sealed class EntryTemplateSelector : DataTemplateSelector
{
    public DataTemplate? TextTemplate { get; set; }

    public DataTemplate? MediaTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container)
    {
        var template = item is ClipboardEntry { Kind: EntryKind.Text or EntryKind.RichText }
            ? TextTemplate
            : MediaTemplate;

        return template ?? base.SelectTemplate(item, container);
    }
}
