using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;
using Heft.Core;

namespace Heft.UI;

/// <summary>One line in a list. Two rows for the same entry are equal, so rows can be made on demand.</summary>
public class Row(FileTree tree, int node)
{
    public readonly FileTree Tree = tree;
    public readonly int Node = node;
    public int Depth;
    public bool Open;

    public string Name => Tree.Name(Node);
    public string Folder => Node == 0 ? "" : Tree.PathOf(Tree.Parent[Node]);
    public string Disk => Format.Bytes(Tree.Disk[Node]);
    public string Files => Tree.IsFolder(Node) ? Tree.FileCount[Node].ToString("N0") : "";
    public string Modified => Format.Date(Tree.Modified[Node]);
    public Thickness Indent => new(Depth * 16, 0, 0, 0);
    public bool IsFolder => Tree.IsFolder(Node);
    public Visibility Arrow => IsFolder && Tree.FileCount[Node] + Tree.Children(Node).Length > 0 ? Visibility.Visible : Visibility.Hidden;
    public string ArrowGlyph => Open ? "\uE70D" : "\uE76C";
    public Visibility FolderIcon => IsFolder ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FileIcon => IsFolder ? Visibility.Collapsed : Visibility.Visible;
    public Brush Swatch => Theme.Of(Tree.CategoryOf(Node));
    public string Note => Tree.Is(Node, NodeFlags.Unreadable) ? "can't be read without admin rights" : Tree.Is(Node, NodeFlags.HardLink) ? "same file as another name" : Tree.Is(Node, NodeFlags.CloudOnly) ? "cloud only" : Tree.Is(Node, NodeFlags.Link) && IsFolder ? "link" : "";

    double Fraction
    {
        get
        {
            long all = Tree.Disk[Node == 0 ? 0 : Tree.Parent[Node]];
            return all <= 0 || Tree.Is(Node, NodeFlags.HardLink) ? 0 : Math.Clamp((double)Tree.Disk[Node] / all, 0, 1);
        }
    }
    public double BarWidth => Fraction * 64;
    public string Percent => Fraction is > 0 and < 0.001 ? "<0.1%" : Fraction.ToString("0.0%");

    public override bool Equals(object? o) => o is Row r && r.GetType() == GetType() && r.Node == Node && ReferenceEquals(r.Tree, Tree);
    public override int GetHashCode() => Node;
    public override string ToString() => $"{Name}, {Disk}";
}

/// <summary>Heading above a set of identical files.</summary>
public sealed class GroupRow(Duplicates.Group group, int live)
{
    public string Title => $"{live} identical copies, {Format.Bytes(group.Size)} each";
    public string Waste => $"{Format.Bytes(group.Size * (live - 1))} extra";
    public override string ToString() => Title;
}

public sealed class TypeRow(string ext, Category kind, long disk, int files, long all)
{
    public string Ext => ext;
    public string Name => ext == "" ? "No extension" : "." + ext;
    public string Kind => Categories.Names[(int)kind];
    public string Disk => Format.Bytes(disk);
    public string Files => files.ToString("N0");
    public Brush Swatch => Theme.Of(kind);
    double Fraction => all <= 0 ? 0 : (double)disk / all;
    public double BarWidth => Fraction * 64;
    public string Percent => Fraction is > 0 and < 0.001 ? "<0.1%" : Fraction.ToString("0.0%");
    public override string ToString() => $"{Name}, {Disk}";
}

/// <summary>A list whose contents can be swapped in one go.</summary>
public sealed class RowList : List<object>, INotifyCollectionChanged
{
    public event NotifyCollectionChangedEventHandler? CollectionChanged;
    public void Changed() => CollectionChanged?.Invoke(this, new(NotifyCollectionChangedAction.Reset));
}

/// <summary>Presents millions of files without building a row for each.</summary>
public sealed class FileRows(FileTree tree, int[] nodes) : IList
{
    public int[] Nodes => nodes;
    public object? this[int i] { get => new Row(tree, nodes[i]); set => throw new NotSupportedException(); }
    public int Count => nodes.Length;
    public int IndexOf(object? o) => o is Row r && ReferenceEquals(r.Tree, tree) ? Array.IndexOf(nodes, r.Node) : -1;
    public bool Contains(object? o) => IndexOf(o) >= 0;
    public bool IsFixedSize => true;
    public bool IsReadOnly => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;
    public void CopyTo(Array a, int at) { for (int i = 0; i < nodes.Length; i++) a.SetValue(this[i], at + i); }
    public IEnumerator GetEnumerator() { for (int i = 0; i < nodes.Length; i++) yield return this[i]; }
    public int Add(object? o) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public void Insert(int i, object? o) => throw new NotSupportedException();
    public void Remove(object? o) => throw new NotSupportedException();
    public void RemoveAt(int i) => throw new NotSupportedException();
}
