using SharpYaml;
using SharpYaml.Events;
using Map = System.Collections.Generic.Dictionary<object, object?>;

namespace GitVersion.Configuration;

// Apply sparse changes to the original source spans. Never write a re-serialized
// document as a fallback: parse and compare the result before presenting it.
internal sealed class WizardYaml(string source)
{
    private string text = source;
    private readonly string newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    internal sealed record Rename(string MapName, string OldName, string NewName);

    internal static string Update(string original, string candidate, IEnumerable<Rename> renames)
    {
        var serializer = new ConfigurationSerializer();
        var editor = new WizardYaml(original);
        foreach (var rename in renames)
        {
            editor.RenameKey(rename);
        }
        var before = serializer.Deserialize<Map>(editor.text);
        var after = serializer.Deserialize<Map>(candidate);
        editor.UpdateMap([], before, after);
        if (!Same(serializer.Deserialize<Map>(editor.text), after))
        {
            throw new WarningException("Cannot safely apply these changes to this YAML layout. The file was left unchanged.");
        }
        return editor.text;
    }

    private void RenameKey(Rename rename)
    {
        foreach (var section in WizardField.Sections)
        {
            var entries = Find([]).Fields.FirstOrDefault(e => e.Key.Value == section.Name).Value?.Fields
                .FirstOrDefault(e => e.Key.Value == rename.MapName).Value?.Fields;
            var token = entries?.FirstOrDefault(e => e.Key.Value == rename.OldName).Key;
            if (token != null)
            {
                Splice(token.Start.Index, token.End.Index, Inline(rename.NewName));
            }
        }
    }

    private static bool Same(object? left, object? right) => (left, right) switch
    {
        (Map a, Map b) => a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var value) && Same(pair.Value, value)),
        (IList a, IList b) => a.Cast<object?>().SequenceEqual(b.Cast<object?>()),
        _ => Equals(left, right)
    };

    private void UpdateMap(string[] path, Map before, Map after)
    {
        // Add siblings first so removing a last entry never leaves a null parent.
        foreach (var (key, value) in after)
        {
            var name = (string)key;
            if (!before.TryGetValue(key, out var previous))
            {
                Add(Find(path), name, value);
            }
            else if (previous is Map oldMap && value is Map newMap)
            {
                UpdateMap([.. path, name], oldMap, newMap);
            }
            else if (!Same(previous, value))
            {
                var node = Find([.. path, name]);
                if (previous is IList oldItems && value is IList newItems && node.Items.Count == oldItems.Count && oldItems.Count > 0)
                {
                    ReplaceList(node, oldItems, newItems);
                }
                else
                {
                    Replace(node, value);
                }
            }
        }
        foreach (var key in before.Keys.Except(after.Keys))
        {
            Remove(Find(path), (string)key);
        }
    }

    private sealed record Node(int Start, int End, bool Flow, List<(Scalar Key, Node Value)> Fields, List<Node> Items);

    private Node Find(string[] path)
    {
        var parser = Parser.CreateParser(new StringReader(this.text));
        do
        {
            parser.MoveNext();
        }
        while (parser.Current is StreamStart or DocumentStart);
        if (parser.Current is StreamEnd)
        {
            return new(this.text.Length, this.text.Length, false, [], []);
        }
        var node = Read(parser);
        foreach (var key in path)
        {
            node = node.Fields.Single(pair => pair.Key.Value == key).Value;
        }
        return node;
    }

    private static Node Read(IParser parser)
    {
        var current = parser.Current!;
        var start = current.Start.Index;
        var end = current.End.Index;
        parser.MoveNext();
        if (current is not (MappingStart or SequenceStart))
        {
            return new(start, end, false, [], []);
        }

        var flow = end > start;
        List<(Scalar, Node)> fields = [];
        List<Node> items = [];
        while (parser.Current is not (MappingEnd or SequenceEnd))
        {
            if (current is MappingStart && parser.Current is Scalar key)
            {
                parser.MoveNext();
                var child = Read(parser);
                fields.Add((key, child));
                end = child.End;
            }
            else if (current is SequenceStart)
            {
                var item = Read(parser);
                items.Add(item);
                end = item.End;
            }
            else
            {
                throw new WarningException("Expected a YAML mapping with scalar keys.");
            }
        }
        if (flow)
        {
            end = parser.Current.End.Index;
        }
        parser.MoveNext();
        return new(start, end, flow, fields, items);
    }

    private void Add(Node parent, string key, object? value)
    {
        if (parent.Flow)
        {
            var prefix = parent.Fields.Count == 0 ? "" : ", ";
            this.text = this.text.Insert(parent.End - 1, $"{prefix}{Quote(key)}: {Inline(value)}");
            return;
        }
        var offset = LineEnd(parent.End);
        var indent = new string(' ', parent.Fields.FirstOrDefault().Key?.Start.Column ?? 0);
        var entry = ConfigurationSerializer.SerializeLegacy(new Map { [key] = value }).TrimEnd('\r', '\n');
        var block = indent + entry.ReplaceLineEndings(this.newline + indent);
        var hasBreak = offset == 0 || this.text[offset - 1] == '\n';
        this.text = this.text.Insert(offset, hasBreak ? block + this.newline : this.newline + block);
    }

    private void Remove(Node parent, string key)
    {
        var index = parent.Fields.FindIndex(entry => entry.Key.Value == key);
        var (token, value) = parent.Fields[index];
        if (parent.Fields.Count == 1)
        {
            Splice(parent.Start, parent.End, "{}");
        }
        else if (parent.Flow)
        {
            var last = index == parent.Fields.Count - 1;
            var start = last ? parent.Fields[index - 1].Value.End : token.Start.Index;
            var end = last ? value.End : parent.Fields[index + 1].Key.Start.Index;
            Splice(start, end, "");
        }
        else
        {
            Splice(token.Start.Index - token.Start.Column, LineEnd(value.End), "");
        }
    }

    private void ReplaceList(Node node, IList before, IList after)
    {
        if (node.Flow || after.Count == 0)
        {
            ReplaceFlowList(node, before, after);
            return;
        }

        // Reuse original item lines, including quotes and inline comments,
        // when a block list is extended, shortened or reordered.
        var indent = Indent(node.Start);
        var available = Enumerable.Range(0, before.Count).ToList();
        var lines = new List<string>();
        foreach (var value in after)
        {
            var index = available.FindIndex(i => Same(before[i], value));
            if (index < 0)
            {
                lines.Add("- " + Inline(value));
                continue;
            }

            var item = node.Items[available[index]];
            available.RemoveAt(index);
            var lineStart = this.text.LastIndexOf('\n', item.Start - 1) + 1 + indent.Length;
            lines.Add(this.text[lineStart..LineEnd(item.End)].TrimEnd('\r', '\n'));
        }
        var end = LineEnd(node.End);
        var suffix = this.text[end - 1] == '\n' ? this.newline : "";
        Splice(node.Start, end, string.Join(this.newline + indent, lines) + suffix);
    }

    private void ReplaceFlowList(Node node, IList before, IList after)
    {
        if (after.Count == 0)
        {
            Replace(node, after);
            return;
        }
        if (after.Count > before.Count)
        {
            var extra = after.Cast<object?>().Skip(before.Count).Select(Inline);
            this.text = this.text.Insert(node.Items[^1].End, ", " + string.Join(", ", extra));
        }
        if (after.Count < before.Count)
        {
            Splice(node.Items[after.Count - 1].End, node.Items[^1].End, "");
        }
        for (var i = Math.Min(before.Count, after.Count) - 1; i >= 0; i--)
        {
            if (!Same(before[i], after[i]))
            {
                Replace(node.Items[i], after[i]);
            }
        }
    }

    private void Replace(Node node, object? value)
    {
        var old = this.text[node.Start..node.End];
        var replacement = value switch
        {
            string str when old.StartsWith('\'') && !str.Contains('\n') => "'" + str.Replace("'", "''", StringComparison.Ordinal) + "'",
            string str when old.StartsWith('"') => Quote(str),
            IList items when !node.Flow && node.Items.Count > 0 && items.Count > 0 =>
                ConfigurationSerializer.SerializeLegacy(items).TrimEnd('\r', '\n').ReplaceLineEndings(this.newline + Indent(node.Start)),
            _ => Inline(value)
        };
        if (old.EndsWith('\n'))
        {
            replacement += this.newline;
        }
        Splice(node.Start, node.End, (old.Length == 0 ? " " : "") + replacement);
    }

    private static string Quote(string text) => "\"" + System.Text.Json.JsonEncodedText.Encode(text) + "\"";

    private static string Inline(object? value) => value switch
    {
        null => "null",
        Map map => "{" + string.Join(", ", map.Select(pair => Quote((string)pair.Key) + ": " + Inline(pair.Value))) + "}",
        IList list => "[" + string.Join(", ", list.Cast<object?>().Select(Inline)) + "]",
        _ => ConfigurationSerializer.SerializeLegacy(value).TrimEnd('\r', '\n')
    };

    private string Indent(int start) => new(' ', start - (this.text.LastIndexOf('\n', start - 1) + 1));

    private int LineEnd(int offset)
    {
        if (offset > 0 && this.text[offset - 1] == '\n')
        {
            return offset;
        }
        var end = this.text.IndexOf('\n', offset);
        return end < 0 ? this.text.Length : end + 1;
    }

    private void Splice(int start, int end, string replacement) =>
        this.text = this.text[..start] + replacement + this.text[end..];
}
