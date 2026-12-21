using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Playnite.SDK.Controls;

namespace DiscordBridge
{
    public static partial class BridgeElements
    {
        /// <summary>
        /// ComposeBox: a RichTextBox over ComposeText that draws emoji as Discord does (Twemoji for standard ones, the server's image for
        /// `&lt;:name:id&gt;`). The text stays ComposeText exactly (an emoji image stands for its characters / markup), the caret ComposeCaret in that
        /// text. Discord's Markdown shows as Discord's box shows it while typing (`Markdown.Parse`, the one tokenizer): the markers stay, dimmed
        /// (DiscordBridge_MarkdownMarkerStyle), the text between them styled. The selection is ComposeCaret + ComposeSelection (FormatBar's buttons
        /// work on it). Keys: Enter sends (a reply / edit too), Shift+Enter a new line, Esc ends a reply / edit / reaction, Ctrl+B / Ctrl+I / Ctrl+U
        /// bold / italic / underline (compose.format); while ComposeSuggestions shows, Up / Down / Enter / Tab / Esc drive it. Transparent,
        /// borderless: the theme's slot (or DiscordBridge_ComposeBoxStyle) draws the frame.
        /// EditBox is the same box over EditText (Discord's inline editor, inside the row being edited): Enter saves, Esc cancels, no files, no
        /// placeholder; it takes the keyboard focus when it appears, as Discord's does.
        /// </summary>
        public sealed class ComposeBoxElement : PluginUserControl
        {
            private readonly RichTextBox _box; private readonly BridgeViewModel _vm; private readonly bool _edit; private bool _writing, _styled;
            private EventHandler<System.ComponentModel.PropertyChangedEventArgs> _text, _caret;
            private string Text { get => _edit ? _vm.EditText : _vm.ComposeText; set { if (_edit) _vm.EditText = value; else _vm.ComposeText = value; } }
            private int Caret { get => _edit ? _vm.EditCaret : _vm.ComposeCaret; set { if (_edit) _vm.EditCaret = value; else _vm.ComposeCaret = value; } }
            private int Selection { get => _edit ? _vm.EditSelection : _vm.ComposeSelection; set { if (_edit) _vm.EditSelection = value; else _vm.ComposeSelection = value; } }

            public ComposeBoxElement(ElementCatalog.Element e, BridgeViewModel vm)
            {
                _vm = vm; DataContext = vm; _edit = e.Path == nameof(BridgeViewModel.EditText);
                _box = new RichTextBox { AcceptsReturn = true, Background = Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = WebTip(e),
                                         Tag = WebOnly(e) ? "web" : null, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                _box.Document.PagePadding = new Thickness(4, 2, 4, 2);
                _box.SetResourceReference(ForegroundProperty, "TextBrush"); _box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "TextBrush");
                _box.SetResourceReference(FontSizeProperty, "FontSize"); _box.SetResourceReference(FontFamilyProperty, "FontFamily");
                _box.SetBinding(IsEnabledProperty, new Binding("CanType"));
                OptionalStyle(_box, "DiscordBridge_ComposeBoxStyle");   // a RichTextBox style (DiscordBridge_TextBoxStyle targets TextBox)
                DataObject.AddPastingHandler(_box, (s, a) =>
                {   // plain text only: pasted formatting would be no message text; its emoji are drawn after the paste. Files (copied in Explorer) are staged, as Discord's box does
                    if (PastedFiles(a.DataObject) is string files) { a.CancelCommand(); if (!_edit) { var _ = vm.RunAsync("attach.add:" + files); } return; }   // an edit takes no files (Discord's neither)
                    var t = a.DataObject.GetDataPresent(DataFormats.UnicodeText) ? (string)a.DataObject.GetData(DataFormats.UnicodeText) : null;
                    if (t == null) { a.CancelCommand(); return; }
                    var d = new DataObject(); d.SetData(DataFormats.UnicodeText, t); a.DataObject = d;
                });
                // RichTextBox enables Paste (and _DoPaste raises Pasting) only for a clipboard holding text/RTF/XAML: Ctrl+V on files did nothing.
                // Files and images are enabled and taken here first
                CommandManager.AddPreviewCanExecuteHandler(_box, (s, a) =>
                {
                    if (a.Command == ApplicationCommands.Paste && !_edit && HasFiles(ClipboardNow())) { a.CanExecute = true; a.Handled = true; }
                });
                CommandManager.AddPreviewExecutedHandler(_box, (s, a) =>
                {
                    if (a.Command == ApplicationCommands.Paste && !_edit && PastedFiles(ClipboardNow()) is string files) { a.Handled = true; var _ = vm.RunAsync("attach.add:" + files); }
                });
                Render(Text, Caret);
                _box.TextChanged += (s, a) => { if (!_writing) Pull(); };
                _box.SelectionChanged += (s, a) =>
                {
                    if (_writing) return;
                    var start = Offset(_box.Selection.Start); var end = _box.Selection.IsEmpty ? start : Offset(_box.Selection.End);
                    _writing = true; try { Selection = end - start; Caret = _box.Selection.IsEmpty ? Offset(_box.CaretPosition) : start; } finally { _writing = false; }
                };
                _text = (s, a) => { if (!_writing && Serialize() != Text) Render(Text, Caret); };
                _caret = (s, a) => { if (!_writing && Caret >= 0 && Offset(_box.CaretPosition) != Caret) { _writing = true; _box.CaretPosition = PositionAt(Caret); _writing = false; } };
                System.ComponentModel.PropertyChangedEventManager.AddHandler(vm, _text, _edit ? nameof(BridgeViewModel.EditText) : nameof(BridgeViewModel.ComposeText));   // weak: the VM outlives theme views
                System.ComponentModel.PropertyChangedEventManager.AddHandler(vm, _caret, _edit ? nameof(BridgeViewModel.EditCaret) : nameof(BridgeViewModel.ComposeCaret));
                _box.PreviewKeyDown += (s, a) =>
                {
                    var sug = vm.FindCompose;   // @ / # / : suggestions open: the keys drive them first, like Discord's
                    if (sug.HasSuggestions && (a.Key == Key.Up || a.Key == Key.Down || a.Key == Key.Tab || a.Key == Key.Escape || a.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0))
                    {
                        if (a.Key == Key.Up || a.Key == Key.Down) sug.Move(a.Key == Key.Down ? 1 : -1);
                        else if (a.Key == Key.Escape) vm.DismissComposeSuggestions();
                        else vm.Pick(sug, sug.Marked);
                        a.Handled = true; return;
                    }
                    // Discord's box: Ctrl+B / I / U format the selection; the RichTextBox's own formatting commands never run (the text is Markdown)
                    var format = Keyboard.Modifiers == ModifierKeys.Control ? (a.Key == Key.B ? "bold" : a.Key == Key.I ? "italic" : a.Key == Key.U ? "underline" : null) : null;
                    if (format != null) { var _ = vm.RunAsync("compose.format:" + format); a.Handled = true; return; }
                    // Enter in EditBox saves the edit (Send finishes it); in ComposeBox while an edit is open in its row it sends nothing (Send would save the edit)
                    if (a.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0) { if (_edit ? Text.Trim().Length > 0 : !vm.EditingInRow && (Text.Trim().Length > 0 || vm.HasComposeAttachments || vm.RecordingVoice)) { var _ = vm.RunAsync("msg.send"); } a.Handled = true; }
                    else if (a.Key == Key.Escape && vm.Composing) { var _ = vm.RunAsync("compose.cancel"); a.Handled = true; }
                };
                // Discord's placeholder over the empty box ("Message #general"; why you cannot send when you cannot). Empty = the VM's text: the document always ends in an empty Run
                var grid = new Grid(); grid.Children.Add(_box);
                Content = grid;
                if (_edit)
                {   // Discord's inline editor takes the focus as it opens, the caret at the end; its keys stay in it (the Messages list around it
                    // opens a row on Enter / Space and moves its selection on the arrows)
                    Loaded += (s, a) => { _box.Focus(); Keyboard.Focus(_box); };
                    _box.KeyDown += (s, a) => a.Handled = true;
                    return;
                }
                var hint = Themed(new TextBlock { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis }, "TextBrushDarker");
                hint.SetBinding(RichTextProperty, new Binding("ComposePlaceholder"));   // "Message @name": the name's emoji drawn
                hint.SetBinding(VisibilityProperty, new Binding("ComposeText") { Converter = VisibleWhenEmpty });
                _box.AllowDrop = true;   // files dropped on the box are staged
                _box.AddHandler(DragOverEvent, new DragEventHandler((s, a) => { if (HasFiles(a.Data)) { a.Effects = DragDropEffects.Copy; a.Handled = true; } }), true);
                _box.AddHandler(DropEvent, new DragEventHandler((s, a) => { if (PastedFiles(a.Data) is string files) { a.Handled = true; var _ = vm.RunAsync("attach.add:" + files); } }), true);
                grid.Children.Add(hint);
            }

            private static bool HasFiles(IDataObject d)
            {
                try { return d != null && (d.GetDataPresent(DataFormats.FileDrop) || !d.GetDataPresent(DataFormats.UnicodeText) && (d.GetDataPresent("PNG") || d.GetDataPresent(DataFormats.Bitmap))); }
                catch (System.Runtime.InteropServices.ExternalException) { return false; }
            }

            /// <summary>The clipboard Paste reads; tests swap it (the real clipboard is the user's).</summary>
            internal static Func<IDataObject> Clipboard_ = Clipboard.GetDataObject;
            private static IDataObject ClipboardNow() { try { return Clipboard_(); } catch (System.Runtime.InteropServices.ExternalException) { return null; } }   // another app holds the clipboard

            /// <summary>Folder for pasted images; emptied by the first paste of a run (staged files live in memory only).</summary>
            internal static string PasteFolder = Path.Combine(Path.GetTempPath(), "DiscordBridge", "paste");
            private static bool _pasteFolderCleared;

            /// <summary>
            /// Files in a paste or a drop as attach.add's argument; null when it holds none. An image without a file or text (a screenshot, a
            /// browser's Copy image) is written as image.png, the name Discord's box gives it: the "PNG" stream when present (keeps alpha), else the bitmap.
            /// </summary>
            internal static string PastedFiles(IDataObject d)
            {
                if (d == null) return null;
                try
                {
                    if (d.GetDataPresent(DataFormats.FileDrop) && d.GetData(DataFormats.FileDrop) is string[] f && f.Length > 0) return string.Join("|", f);
                    if (d.GetDataPresent(DataFormats.UnicodeText)) return null;   // Excel/Word copies carry a picture of the text too: the text wins
                    byte[] png = null;
                    if (d.GetDataPresent("PNG") && d.GetData("PNG") is MemoryStream ms) png = ms.ToArray();
                    else if (d.GetDataPresent(DataFormats.Bitmap) && d.GetData(DataFormats.Bitmap) is BitmapSource bmp)
                    {
                        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                        using (var o = new MemoryStream()) { enc.Save(o); png = o.ToArray(); }
                    }
                    if (png == null || png.Length == 0) return null;
                    if (!_pasteFolderCleared) { _pasteFolderCleared = true; try { if (Directory.Exists(PasteFolder)) Directory.Delete(PasteFolder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
                    var dir = Path.Combine(PasteFolder, Guid.NewGuid().ToString("N").Substring(0, 8)); Directory.CreateDirectory(dir);   // one folder per paste: every one keeps the name image.png
                    var path = Path.Combine(dir, "image.png"); File.WriteAllBytes(path, png);
                    return path;
                }
                catch (System.Runtime.InteropServices.ExternalException) { return null; }   // the data's owner went away or holds the clipboard
            }

            /// <summary>The user typed: the text and caret to the VM; an emoji that arrived as characters (typed, pasted) is drawn as an image.</summary>
            private void Pull()
            {
                var text = Serialize(); var caret = Offset(_box.CaretPosition);
                _writing = true; try { Text = text; Caret = caret; Selection = 0; } finally { _writing = false; }   // typing replaced the selection
                // an emoji typed as characters becomes its image; Markdown restyles (typing into a styled run takes its style until then)
                if (_styled || Markdown.Parse(text).Count > 0 || Flat().Any(x => x.inl is Run r && Emoji.SplitMarkup(r.Text).Any(p => p.IsEmoji))) Render(text, caret);
            }

            private void Render(string text, int caret)
            {
                _writing = true;
                try
                {
                    var p = new Paragraph(); text = text ?? "";
                    var spans = Markdown.Parse(text); _styled = spans.Count > 0;
                    foreach (var part in Markdown.Stylize(Emoji.SplitMarkup(text), spans))
                    {
                        if (part.IsEmoji)
                        {
                            var img = new Image { Height = 20, Width = 20, ToolTip = part.Text, Stretch = Stretch.Uniform };
                            img.SetBinding(Image.SourceProperty, new Binding { Source = part.ImageUrl, Converter = UrlToImage, ConverterParameter = 32 });
                            Animate(img, part.ImageUrl, 32);
                            p.Inlines.Add(new InlineUIContainer(img) { Tag = part.Text, BaselineAlignment = BaselineAlignment.Center });
                            continue;
                        }
                        var lines = part.Text.Split('\n');   // a run never holds a line break: Flat() counts LineBreaks as "\n"
                        for (var i = 0; i < lines.Length; i++)
                        {
                            if (i > 0) p.Inlines.Add(new LineBreak());
                            if (lines[i].Length == 0) continue;
                            var run = new Run(lines[i]); Styled(run, part, _box, 1, true); p.Inlines.Add(run);
                        }
                    }
                    p.Inlines.Add(new Run(""));   // the caret has a run to type into after a trailing emoji
                    _box.Document.Blocks.Clear(); _box.Document.Blocks.Add(p);
                    _box.CaretPosition = caret < 0 ? _box.Document.ContentEnd : PositionAt(caret);
                    if (caret >= 0 && Selection > 0) _box.Selection.Select(PositionAt(caret), PositionAt(caret + Selection));   // compose.format keeps the formatted text selected
                }
                finally { _writing = false; }
            }

            /// <summary>The document's pieces in order: runs (their text), line breaks ("\n"), emoji (their markup), paragraph breaks (null, "\n").</summary>
            private IEnumerable<(Inline inl, string text)> Flat()
            {
                var first = true;
                foreach (var b in _box.Document.Blocks)
                {
                    if (!first) yield return (null, "\n"); first = false;
                    if (b is Paragraph p) foreach (var x in Flat(p.Inlines)) yield return x;
                    else yield return (null, new TextRange(b.ContentStart, b.ContentEnd).Text);
                }
            }
            private static IEnumerable<(Inline, string)> Flat(InlineCollection inlines)
            {
                foreach (var i in inlines)
                {
                    if (i is Span sp) { foreach (var x in Flat(sp.Inlines)) yield return x; }
                    else if (i is Run r) yield return (r, r.Text);
                    else if (i is LineBreak) yield return (i, "\n");
                    else if (i is InlineUIContainer u) yield return (u, u.Tag as string ?? "");
                }
            }
            private string Serialize() => string.Concat(Flat().Select(x => x.text));

            /// <summary>A document position → its offset in the serialized text (an emoji counts as its markup).</summary>
            private int Offset(TextPointer at)
            {
                var n = 0;
                foreach (var (inl, t) in Flat())
                {
                    if (inl == null) { n += t.Length; continue; }
                    if (inl is Run r && r.ContentStart.CompareTo(at) <= 0 && at.CompareTo(r.ContentEnd) <= 0) return n + r.ContentStart.GetOffsetToPosition(at);
                    if (at.CompareTo(inl.ElementStart) <= 0) return n;
                    n += t.Length;
                }
                return n;
            }
            /// <summary>An offset in the serialized text → a document position (inside an emoji's markup: before the emoji).</summary>
            private TextPointer PositionAt(int offset)
            {
                var n = 0;
                foreach (var (inl, t) in Flat())
                {
                    if (inl == null) { n += t.Length; continue; }
                    if (inl is Run r && offset <= n + t.Length) return r.ContentStart.GetPositionAtOffset(Math.Max(0, offset - n)) ?? r.ContentEnd;
                    if (!(inl is Run) && offset < n + t.Length) return inl.ElementStart;
                    n += t.Length;
                }
                return _box.Document.ContentEnd;
            }
        }
    }
}
