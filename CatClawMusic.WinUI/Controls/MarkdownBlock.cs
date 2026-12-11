using System;
using System.Collections.Generic;
using CatClawMusic.Core.AI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using CoreBlock = CatClawMusic.Core.AI.MarkdownBlock;

namespace CatClawMusic.WinUI.Controls;

/// <summary>
/// 轻量 Markdown 渲染控件（对齐 Android ChatMarkdown 的最小可用子集）：
/// 标题 / 段落 / 无序列表 / 引用 / 围栏代码块 + 行内粗体、斜体、代码、链接。
/// 只用于 AI 回复正文，不做完整 CommonMark。
/// </summary>
public sealed class MarkdownBlock : ContentControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(MarkdownBlock), new PropertyMetadata("", OnTextChanged));

    private static readonly SolidColorBrush CodeBackground = new(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush CodeForeground = new(Color.FromArgb(0xFF, 0xBF, 0xE3, 0xFF));
    private static readonly SolidColorBrush AccentForeground = new(Color.FromArgb(0xFF, 0x9D, 0xB4, 0xE0));
    private static readonly SolidColorBrush QuoteForeground = new(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));

    public MarkdownBlock()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MarkdownBlock block) block.Rebuild();
    }

    private void Rebuild()
    {
        var panel = new StackPanel { Spacing = 5 };
        foreach (CoreBlock block in MarkdownLite.Parse(Text))
        {
            panel.Children.Add(CreateElement(block));
        }
        Content = panel;
    }

    private UIElement CreateElement(CoreBlock block)
    {
        return block.Kind switch
        {
            MarkdownBlockKind.Heading1 => Heading(block, 19),
            MarkdownBlockKind.Heading2 => Heading(block, 17),
            MarkdownBlockKind.Heading3 => Heading(block, 15),
            MarkdownBlockKind.Bullet => Bullet(block),
            MarkdownBlockKind.Quote => Quote(block),
            MarkdownBlockKind.Code => Code(block),
            _ => Paragraph(block),
        };
    }

    private TextBlock Heading(CoreBlock block, double size)
    {
        var text = new TextBlock
        {
            FontSize = size,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 2),
            IsTextSelectionEnabled = true,
        };
        AppendInlines(text, block.Inlines);
        ApplyForeground(text);
        return text;
    }

    private TextBlock Paragraph(CoreBlock block)
    {
        var text = new TextBlock
        {
            FontSize = 14,
            LineHeight = 21,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        };
        AppendInlines(text, block.Inlines);
        ApplyForeground(text);
        return text;
    }

    private UIElement Bullet(CoreBlock block)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var dot = new TextBlock { Text = "•", FontSize = 14, Opacity = 0.75, Margin = new Thickness(2, 0, 0, 0) };
        var content = new TextBlock { FontSize = 14, LineHeight = 21, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        AppendInlines(content, block.Inlines);
        ApplyForeground(content);
        Grid.SetColumn(content, 1);
        row.Children.Add(dot);
        row.Children.Add(content);
        return row;
    }

    private UIElement Quote(CoreBlock block)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var bar = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
            CornerRadius = new CornerRadius(1),
        };
        var content = new TextBlock
        {
            FontSize = 13.5,
            LineHeight = 21,
            TextWrapping = TextWrapping.Wrap,
            Foreground = QuoteForeground,
            FontStyle = Windows.UI.Text.FontStyle.Italic,
            IsTextSelectionEnabled = true,
        };
        AppendInlines(content, block.Inlines);
        Grid.SetColumn(content, 1);
        grid.Children.Add(bar);
        grid.Children.Add(content);
        return grid;
    }

    private UIElement Code(CoreBlock block)
    {
        var content = new TextBlock
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12.5,
            LineHeight = 19,
            TextWrapping = TextWrapping.Wrap,
            Foreground = CodeForeground,
            Text = block.RawText,
            IsTextSelectionEnabled = true,
        };
        return new Border
        {
            Background = CodeBackground,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Child = content,
        };
    }

    private void AppendInlines(TextBlock target, IReadOnlyList<MarkdownInline> inlines)
    {
        foreach (MarkdownInline item in inlines)
        {
            if (item.LinkUrl is not null && Uri.TryCreate(item.LinkUrl, UriKind.Absolute, out Uri? uri))
            {
                try
                {
                    var link = new Hyperlink { NavigateUri = uri };
                    link.Inlines.Add(new Run { Text = item.Text, Foreground = AccentForeground });
                    target.Inlines.Add(link);
                }
                catch
                {
                    target.Inlines.Add(new Run { Text = item.Text, Foreground = AccentForeground });
                }
                continue;
            }

            var run = new Run { Text = item.Text };
            if (item.Bold) run.FontWeight = FontWeights.Bold;
            if (item.Italic) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
            if (item.Code)
            {
                run.FontFamily = new FontFamily("Consolas");
                run.Foreground = CodeForeground;
            }
            target.Inlines.Add(run);
        }
    }

    private void ApplyForeground(TextBlock target)
    {
        if (Foreground is not null) target.Foreground = Foreground;
    }
}