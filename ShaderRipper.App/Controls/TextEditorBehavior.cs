using System.Reflection;
using System.Xml;
using Avalonia;
using AvaloniaEdit;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;

namespace ShaderRipper.App.Controls;

/// <summary>
/// Attached properties enabling one-way ViewModel text binding and embedded HLSL highlighting
/// on AvaloniaEdit <see cref="TextEditor"/> controls.
/// </summary>
public static class TextEditorBehavior
{
    private static readonly Lazy<IHighlightingDefinition?> HlslDefinition = new(LoadHlslDefinition);

    public static readonly AttachedProperty<string?> BindableTextProperty =
        AvaloniaProperty.RegisterAttached<TextEditor, string?>(
            "BindableText",
            typeof(TextEditorBehavior));

    public static readonly AttachedProperty<bool> UseHlslHighlightingProperty =
        AvaloniaProperty.RegisterAttached<TextEditor, bool>(
            "UseHlslHighlighting",
            typeof(TextEditorBehavior));

    static TextEditorBehavior()
    {
        BindableTextProperty.Changed.AddClassHandler<TextEditor>(OnBindableTextChanged);
        UseHlslHighlightingProperty.Changed.AddClassHandler<TextEditor>(OnUseHlslHighlightingChanged);
    }

    public static string? GetBindableText(TextEditor element) => element.GetValue(BindableTextProperty);
    public static void SetBindableText(TextEditor element, string? value) => element.SetValue(BindableTextProperty, value);

    public static bool GetUseHlslHighlighting(TextEditor element) => element.GetValue(UseHlslHighlightingProperty);
    public static void SetUseHlslHighlighting(TextEditor element, bool value) => element.SetValue(UseHlslHighlightingProperty, value);

    private static void OnBindableTextChanged(TextEditor editor, AvaloniaPropertyChangedEventArgs args)
    {
        string text = args.NewValue as string ?? string.Empty;
        if (!string.Equals(editor.Document.Text, text, StringComparison.Ordinal))
        {
            editor.Document.Text = text;
            editor.CaretOffset = 0;
        }
    }

    private static void OnUseHlslHighlightingChanged(TextEditor editor, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.NewValue is true)
        {
            editor.SyntaxHighlighting = HlslDefinition.Value;
        }
        else
        {
            editor.SyntaxHighlighting = null;
        }
    }

    private static IHighlightingDefinition? LoadHlslDefinition()
    {
        try
        {
            Assembly asm = typeof(TextEditorBehavior).Assembly;
            string? resourceName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("Hlsl.xshd", StringComparison.OrdinalIgnoreCase));

            if (resourceName is null)
            {
                return null;
            }

            using Stream? stream = asm.GetManifestResourceStream(resourceName);
            if (stream is null)
            {
                return null;
            }

            using var reader = XmlReader.Create(stream);
            return HighlightingLoader.Load(reader, HighlightingManager.Instance);
        }
        catch
        {
            return null;
        }
    }
}
