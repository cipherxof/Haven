using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;
using HavenStudio.Editors;
using HavenStudio.Services.Scripting;

namespace HavenStudio.Views;

/// <summary>Text editor for GCL scripts and their resource lists.</summary>
public sealed class GclTextEditor : TextEditor
{
    private const string IndentText = "    ";

    public static readonly DirectProperty<GclTextEditor, GclEditorViewModel?> EditorProperty =
        AvaloniaProperty.RegisterDirect<GclTextEditor, GclEditorViewModel?>(
            nameof(Editor), control => control.Editor, (control, value) => control.Editor = value);

    private readonly Colorizer _colorizer;
    private readonly ProblemRenderer _problemRenderer;
    private readonly Popup _hoverPopup;
    private readonly Stack<int> _visited = [];
    private GclEditorViewModel? _editor;
    private FoldingManager? _foldings;
    private CompletionWindow? _completion;

    public GclTextEditor()
    {
        _colorizer = new Colorizer(this);
        _problemRenderer = new ProblemRenderer(this);
        ShowLineNumbers = true;
        LineNumbersMargin = new Thickness(6, 0, 10, 0);
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        Options.ConvertTabsToSpaces = true;
        Options.IndentationSize = IndentText.Length;
        Options.EnableHyperlinks = false;
        Options.EnableEmailHyperlinks = false;
        Options.HighlightCurrentLine = true;
        TextArea.TextView.CurrentLineBackground = new SolidColorBrush(Color.Parse("#0DFFFFFF"));
        TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent);
        TextArea.TextView.LineTransformers.Add(_colorizer);
        TextArea.TextView.BackgroundRenderers.Add(_problemRenderer);
        TextArea.TextEntered += OnTextEntered;
        TextArea.IndentationStrategy = new BlockIndentation();
        _hoverPopup = new Popup
        {
            PlacementTarget = TextArea.TextView,
            Placement = PlacementMode.Pointer,
            VerticalOffset = 14,
            IsLightDismissEnabled = false,
            IsHitTestVisible = false
        };
        LogicalChildren.Add(_hoverPopup);
        PointerHover += OnPointerHover;
        PointerHoverStopped += (_, _) => _hoverPopup.IsOpen = false;
        AddHandler(PointerPressedEvent, OnPreviewPointerPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnPreviewKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    protected override Type StyleKeyOverride => typeof(TextEditor);

    /// <summary>True for the resource list, false for the script.</summary>
    public bool IsResourceList { get; set; }

    public GclEditorViewModel? Editor
    {
        get => _editor;
        set
        {
            var previous = _editor;
            if (!SetAndRaise(EditorProperty, ref _editor, value))
            {
                return;
            }
            if (previous != null)
            {
                previous.AnalysisChanged -= OnAnalysisChanged;
                previous.PropertyChanged -= OnEditorPropertyChanged;
            }
            if (_foldings != null)
            {
                FoldingManager.Uninstall(_foldings);
                _foldings = null;
            }
            if (value == null)
            {
                return;
            }
            Document = IsResourceList ? value.Resources : value.Script;
            if (!IsResourceList)
            {
                _foldings = FoldingManager.Install(TextArea);
                foreach (var margin in TextArea.LeftMargins.OfType<FoldingMargin>())
                {
                    margin[!FoldingMargin.FoldingMarkerBrushProperty] = Resource("MutedTextBrush");
                    margin[!FoldingMargin.SelectedFoldingMarkerBrushProperty] = Resource("AppTextBrush");
                    margin[!FoldingMargin.FoldingMarkerBackgroundBrushProperty] = Resource("PanelBackgroundBrush");
                    margin[!FoldingMargin.SelectedFoldingMarkerBackgroundBrushProperty] = Resource("HoverBackgroundBrush");
                }

                static DynamicResourceExtension Resource(string key) => new(key);
            }
            value.AnalysisChanged += OnAnalysisChanged;
            value.PropertyChanged += OnEditorPropertyChanged;
            IsReadOnly = value.IsReadOnly;
            OnAnalysisChanged();
        }
    }

    /// <summary>Moves the caret to an offset and shows it.</summary>
    public void GoTo(int offset)
    {
        offset = Math.Clamp(offset, 0, Document.TextLength);
        CaretOffset = offset;
        TextArea.Selection = Selection.Create(TextArea, offset, offset);
        var location = Document.GetLocation(offset);
        // Scrolling needs the layout of an editor that may just have become visible.
        Dispatcher.UIThread.Post(() =>
        {
            ScrollTo(location.Line, location.Column);
            TextArea.Focus();
        }, DispatcherPriority.Background);
    }

    /// <summary>Remembers the position for <see cref="GoBack"/>.</summary>
    public void RememberPosition()
    {
        if (_visited.Count == 0 || _visited.Peek() != CaretOffset)
        {
            _visited.Push(CaretOffset);
        }
    }

    public void GoBack()
    {
        if (_visited.TryPop(out var offset))
        {
            GoTo(offset);
        }
    }

    public void GoToDefinition()
    {
        if (_editor?.References is { } references &&
            GclLanguageService.FindWord(Document.Text, CaretOffset) is var (_, word) &&
            GclLanguageService.FindDefinition(references, word) is { } location)
        {
            RememberPosition();
            _editor.Navigate(location);
        }
    }

    public void ShowUses() => _editor?.ShowUses(CaretOffset);

    public void ToggleComment()
    {
        if (IsReadOnly)
        {
            return;
        }
        var first = Document.GetLineByOffset(SelectionStart).LineNumber;
        var last = Document.GetLineByOffset(SelectionStart + SelectionLength).LineNumber;
        var lines = Enumerable.Range(first, last - first + 1)
            .Select(Document.GetLineByNumber)
            .Where(line => !string.IsNullOrWhiteSpace(Document.GetText(line)))
            .ToArray();
        var isCommented = lines.All(line => Document.GetText(line).TrimStart().StartsWith('#'));
        using (Document.RunUpdate())
        {
            foreach (var line in lines)
            {
                var text = Document.GetText(line);
                var start = line.Offset + text.Length - text.TrimStart().Length;
                if (!isCommented)
                {
                    Document.Insert(start, "# ");
                }
                else
                {
                    Document.Remove(start, text.TrimStart().StartsWith("# ") ? 2 : 1);
                }
            }
        }
    }

    public void ShowCompletions(bool wasRequested)
    {
        if (_editor?.References is not { } references || IsReadOnly || IsResourceList || _completion != null ||
            GclLanguageService.GetCompletions(
                references, _editor.Language.Snippets, Document.Text, CaretOffset, wasRequested) is not { } completions)
        {
            return;
        }
        var window = new CompletionWindow(TextArea)
        {
            StartOffset = completions.Offset,
            CloseWhenCaretAtBeginning = !wasRequested,
            Width = 560,
            MaxHeight = 340
        };
        window.CompletionList.IsFiltering = true;
        for (var index = 0; index < completions.Items.Count; index++)
        {
            window.CompletionList.CompletionData.Add(new CompletionItem(completions.Items[index], -index));
        }
        var typed = Document.GetText(completions.Offset, CaretOffset - completions.Offset);
        window.CompletionList.SelectItem(typed);
        if (typed.Length > 0 && window.CompletionList.CurrentList is { Count: 0 })
        {
            return;
        }
        window.Closed += (_, _) => _completion = null;
        _completion = window;
        window.Show();
    }

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (e.Text is not { Length: 1 } text)
        {
            return;
        }
        if (text[0] == '}')
        {
            AlignClosingBrace();
        }
        else if (char.IsAsciiLetterOrDigit(text[0]) || text[0] is '@' or '$' or '-' or ':' or '_' or '[')
        {
            ShowCompletions(wasRequested: false);
        }
    }

    /// <summary>Moves a closing brace that is alone on its line back by one level.</summary>
    private void AlignClosingBrace()
    {
        var line = Document.GetLineByOffset(CaretOffset);
        var text = Document.GetText(line);
        if (text.Trim() == "}" && text.StartsWith(IndentText) && line.PreviousLine is { } previous)
        {
            var above = Document.GetText(previous);
            var indent = above.Length - above.TrimStart().Length;
            var expected = above.TrimEnd().EndsWith('{') ? indent : Math.Max(0, indent - IndentText.Length);
            Document.Replace(line.Offset, text.Length, new string(' ', expected) + "}");
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        Action? run = (e.Key, e.KeyModifiers) switch
        {
            (Key.F12, KeyModifiers.None) => GoToDefinition,
            (Key.F12, KeyModifiers.Shift) => ShowUses,
            (Key.Left, KeyModifiers.Alt) => GoBack,
            (Key.Space, KeyModifiers.Control) => () => ShowCompletions(wasRequested: true),
            (Key.OemQuestion or Key.Divide, KeyModifiers.Control) => ToggleComment,
            _ => null
        };
        if (run != null)
        {
            e.Handled = true;
            run();
        }
    }

    private void OnPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _hoverPopup.IsOpen = false;
        var point = e.GetCurrentPoint(this);
        if (GetPositionFromPoint(point.Position) is not { } position)
        {
            return;
        }
        if (point.Properties.IsLeftButtonPressed && e.KeyModifiers == KeyModifiers.Control)
        {
            CaretOffset = Document.GetOffset(position.Location);
            GoToDefinition();
            e.Handled = true;
        }
        else if (point.Properties.IsRightButtonPressed && SelectionLength == 0)
        {
            // The menu acts on the word under the pointer.
            CaretOffset = Document.GetOffset(position.Location);
        }
    }

    private void OnPointerHover(object? sender, PointerEventArgs e)
    {
        if (_editor?.References is not { } references || GetPositionFromPoint(e.GetPosition(this)) is not { } position ||
            position.IsAtEndOfLine)
        {
            return;
        }
        var offset = Document.GetOffset(position.Location);
        var problems = _problemRenderer.FindAt(offset).Select(problem => problem.Message).ToArray();
        var hover = GclLanguageService.GetHover(references, Document.Text, offset);
        if (hover == null && problems.Length == 0)
        {
            return;
        }
        _hoverPopup.Child = BuildHover(hover, problems);
        _hoverPopup.IsOpen = true;
    }

    private Border BuildHover(GclHover? hover, string[] problems)
    {
        var panel = new StackPanel { Spacing = 6, MaxWidth = 680 };
        foreach (var problem in problems)
        {
            panel.Children.Add(Text(problem, "AppTextBrush"));
        }
        if (hover != null)
        {
            var title = Text(hover.Title, "AppTextBrush");
            title.FontWeight = FontWeight.SemiBold;
            title.FontFamily = FontFamily;
            panel.Children.Add(title);
            if (hover.Detail.Length > 0)
            {
                panel.Children.Add(Text(hover.Detail, "SecondaryTextBrush"));
            }
            if (hover.Code.Length > 0)
            {
                var code = Text(hover.Code, "SecondaryTextBrush");
                code.FontFamily = FontFamily;
                code.FontSize = 13;
                code.TextWrapping = TextWrapping.NoWrap;
                code.TextTrimming = TextTrimming.CharacterEllipsis;
                panel.Children.Add(code);
            }
        }
        var border = new Border { Child = panel, Padding = new Thickness(12, 10) };
        border.Classes.Add("floating");
        return border;

        TextBlock Text(string text, string brush) => new()
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            [!TextBlock.ForegroundProperty] = this.GetResourceObservable(brush).ToBinding()
        };
    }

    private void OnEditorPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GclEditorViewModel.IsReadOnly))
        {
            IsReadOnly = _editor!.IsReadOnly;
        }
        else if (e.PropertyName == nameof(GclEditorViewModel.Language))
        {
            _colorizer.Reset();
            TextArea.TextView.Redraw();
        }
    }

    private void OnAnalysisChanged()
    {
        _problemRenderer.Update();
        var analysis = _editor?.Analysis;
        // An analysis can be older than the text. The next one corrects the folds.
        if (_foldings != null && analysis != null && analysis.Source.Script.Length == Document.TextLength)
        {
            _foldings.UpdateFoldings(analysis.Outline
                .Select(item => (Start: Document.GetLineByOffset(item.Offset).EndOffset, End: LastBrace(item)))
                .Where(range => range.End > range.Start)
                .Select(range => new NewFolding(range.Start, range.End) { Name = " …" }), -1);
        }
        TextArea.TextView.InvalidateLayer(KnownLayer.Selection);

        int LastBrace(GclOutlineItem item)
        {
            var brace = analysis!.Source.Script.LastIndexOf('}', Math.Max(item.Offset, item.EndOffset - 1));
            return brace > item.Offset ? brace + 1 : 0;
        }
    }

    /// <summary>Colours lines with the grammar of the GCL extension.</summary>
    private sealed class Colorizer(GclTextEditor owner) : DocumentColorizingTransformer
    {
        private const int CacheSize = 2000;
        private const int MaximumLineLength = 4000;

        /// <summary>Scope prefixes, most specific first.</summary>
        private static readonly (string Scope, IBrush Brush)[] Colors =
        [
            ("comment.block.documentation", Brush("#6C7079")),
            ("comment", Brush("#737883")),
            ("constant.character.escape", Brush("#E8C07D")),
            ("string", Brush("#8FD18A")),
            ("storage.modifier.string-encoding", Brush("#5FB3A1")),
            ("keyword.declaration", Brush("#FF86B8")),
            ("keyword.control", Brush("#FF86B8")),
            ("keyword.operator", Brush("#C3C6CC")),
            ("keyword", Brush("#8D919A")),
            ("entity.name.function.command", Brush("#7DB2FF")),
            ("entity.name.function.proc", Brush("#FFD25C")),
            ("entity.name.type.label", Brush("#7DB2FF")),
            ("support.function", Brush("#FFD25C")),
            ("variable.parameter.option", Brush("#B09AFF")),
            ("variable.other.constant.resource", Brush("#FF9F5A")),
            ("variable", Brush("#45D6AC")),
            ("constant.numeric", Brush("#FF9F5A")),
            ("storage.type", Brush("#6C9A8B")),
            ("punctuation", Brush("#6C7079"))
        ];

        private readonly Dictionary<string, List<(int Start, int Length, IBrush Brush)>> _cache = [];

        public void Reset() => _cache.Clear();

        protected override void ColorizeLine(DocumentLine line)
        {
            if (owner._editor == null || line.Length is 0 or > MaximumLineLength)
            {
                return;
            }
            var text = CurrentContext.Document.GetText(line);
            if (!_cache.TryGetValue(text, out var spans))
            {
                if (_cache.Count >= CacheSize)
                {
                    _cache.Clear();
                }
                spans = [];
                foreach (var span in owner._editor.Language.Grammar.Tokenize(text))
                {
                    if (Array.Find(Colors, color => span.Scope.StartsWith(color.Scope, StringComparison.Ordinal))
                        is { Brush: { } brush })
                    {
                        spans.Add((span.Start, span.Length, brush));
                    }
                }
                _cache[text] = spans;
            }
            foreach (var (start, length, brush) in spans)
            {
                ChangeLinePart(line.Offset + start, line.Offset + start + length, element =>
                    element.TextRunProperties.SetForegroundBrush(brush));
            }
        }

        private static IBrush Brush(string color) => new SolidColorBrush(Color.Parse(color)).ToImmutable();
    }

    /// <summary>Underlines problems. The underlines move with the text until the next analysis.</summary>
    private sealed class ProblemRenderer(GclTextEditor owner) : IBackgroundRenderer
    {
        private const double Step = 3;
        private static readonly IPen ErrorPen = new Pen(Brush.Parse("#FF7B72"), 1.3).ToImmutable();
        private static readonly IPen WarningPen = new Pen(Brush.Parse("#FFD25C"), 1.3).ToImmutable();
        private static readonly IPen HintPen = new Pen(Brush.Parse("#6C7079"), 1.3).ToImmutable();

        private TextSegmentCollection<Problem> _problems = [];

        public sealed class Problem : TextSegment
        {
            public required string Message { get; init; }
            public required GclSeverity Severity { get; init; }
        }

        public KnownLayer Layer => KnownLayer.Selection;

        public IEnumerable<Problem> FindAt(int offset) => _problems.FindSegmentsContaining(offset);

        public void Update()
        {
            var problems = new TextSegmentCollection<Problem>(owner.Document);
            foreach (var item in owner._editor?.Problems ?? [])
            {
                if (item.Diagnostic is { } diagnostic && diagnostic.IsInResources == owner.IsResourceList &&
                    item.Location.Offset < owner.Document.TextLength)
                {
                    problems.Add(new Problem
                    {
                        StartOffset = item.Location.Offset,
                        Length = Math.Min(diagnostic.Length, owner.Document.TextLength - item.Location.Offset),
                        Message = diagnostic.Message,
                        Severity = diagnostic.Severity
                    });
                }
            }
            _problems = problems;
        }

        public void Draw(TextView textView, DrawingContext context)
        {
            if (!textView.VisualLinesValid || textView.VisualLines.Count == 0)
            {
                return;
            }
            var start = textView.VisualLines[0].FirstDocumentLine.Offset;
            var end = textView.VisualLines[^1].LastDocumentLine.EndOffset;
            foreach (var problem in _problems.FindOverlappingSegments(start, end - start))
            {
                var pen = problem.Severity switch
                {
                    GclSeverity.Error => ErrorPen,
                    GclSeverity.Warning => WarningPen,
                    _ => HintPen
                };
                foreach (var area in BackgroundGeometryBuilder.GetRectsForSegment(textView, problem, false))
                {
                    var geometry = new StreamGeometry();
                    using (var path = geometry.Open())
                    {
                        path.BeginFigure(area.BottomLeft, isFilled: false);
                        var width = Math.Max(area.Width, 2 * Step);
                        for (var (x, isUp) = (Step, true); x <= width; x += Step, isUp = !isUp)
                        {
                            path.LineTo(new Point(area.Left + x, area.Bottom - (isUp ? 2.5 : 0)));
                        }
                        path.EndFigure(false);
                    }
                    context.DrawGeometry(null, pen, geometry);
                }
            }
        }
    }

    /// <summary>Starts a new line as deep as the previous one, and one level deeper inside a new block.</summary>
    private sealed class BlockIndentation : AvaloniaEdit.Indentation.IIndentationStrategy
    {
        public void IndentLine(TextDocument document, DocumentLine line)
        {
            if (line.PreviousLine is not { } previous)
            {
                return;
            }
            var above = document.GetText(previous);
            var indent = above[..^above.TrimStart().Length];
            if (above.TrimEnd().EndsWith('{') ||
                above.TrimEnd().EndsWith('\\') && !IsContinued(document, previous))
            {
                indent += IndentText;
            }
            else if (!above.TrimEnd().EndsWith('\\') && IsContinued(document, previous) && indent.StartsWith(IndentText))
            {
                indent = indent[IndentText.Length..];
            }
            var current = TextUtilities.GetWhitespaceAfter(document, line.Offset);
            document.Replace(current.Offset, current.Length, indent, OffsetChangeMappingType.RemoveAndInsert);
        }

        public void IndentLines(TextDocument document, int beginLine, int endLine)
        {
        }

        private static bool IsContinued(TextDocument document, DocumentLine line) =>
            line.PreviousLine is { } previous && document.GetText(previous).TrimEnd().EndsWith('\\');
    }

    private sealed class CompletionItem(GclCompletion completion, double priority) : ICompletionData
    {
        public IImage? Image => null;
        public string Text => completion.FilterText;
        public double Priority => priority;
        public object? Description => null;

        public object Content
        {
            get
            {
                var label = new TextBlock { Text = completion.Label, TextTrimming = TextTrimming.CharacterEllipsis };
                var detail = new TextBlock
                {
                    Text = completion.Detail.ReplaceLineEndings(" "),
                    Opacity = 0.6,
                    FontSize = 13,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                };
                Grid.SetColumn(detail, 1);
                return new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,*"),
                    ColumnSpacing = 14,
                    Width = 510,
                    Children = { label, detail }
                };
            }
        }

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
        {
            var document = textArea.Document;
            if (completion.Kind != GclCompletionKind.Snippet)
            {
                document.Replace(completionSegment, completion.InsertText);
                return;
            }
            var line = document.GetLineByOffset(completionSegment.Offset);
            var before = document.GetText(line.Offset, completionSegment.Offset - line.Offset);
            var indent = before[..(before.Length - before.TrimStart().Length)];
            var (text, start, length) = ExpandSnippet(
                completion.InsertText.Replace("\n", "\n" + indent).Replace("\t", IndentText));
            var offset = completionSegment.Offset;
            document.Replace(completionSegment, text);
            textArea.Caret.Offset = offset + start + length;
            textArea.Selection = Selection.Create(textArea, offset + start, offset + start + length);
        }
    }

    /// <summary>
    /// Resolves ${1:text} and $0 of a snippet. Returns the text and the first field, which is selected after inserting.
    /// </summary>
    public static (string Text, int Start, int Length) ExpandSnippet(string snippet)
    {
        var output = new System.Text.StringBuilder();
        var first = (Order: int.MaxValue, Start: 0, Length: 0);
        for (var index = 0; index < snippet.Length; index++)
        {
            if (snippet[index] != '$' || index + 1 == snippet.Length)
            {
                output.Append(snippet[index]);
                continue;
            }
            var isBraced = snippet[index + 1] == '{';
            var digits = index + (isBraced ? 2 : 1);
            var end = digits;
            while (end < snippet.Length && char.IsAsciiDigit(snippet[end]))
            {
                end++;
            }
            var close = isBraced ? snippet.IndexOf('}', end) : end - 1;
            if (end == digits || close < 0)
            {
                output.Append('$');
                continue;
            }
            var number = int.Parse(snippet.AsSpan(digits, end - digits), NumberStyles.None, CultureInfo.InvariantCulture);
            var text = isBraced && snippet[end] == ':' ? snippet[(end + 1)..close] : string.Empty;
            // $0 is where the caret goes last.
            var order = number == 0 ? int.MaxValue - 1 : number;
            if (order < first.Order)
            {
                first = (order, output.Length, text.Length);
            }
            output.Append(text);
            index = close;
        }
        return first.Order == int.MaxValue
            ? (output.ToString(), output.Length, 0)
            : (output.ToString(), first.Start, first.Length);
    }
}
