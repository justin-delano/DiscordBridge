using System.Collections.Generic;
using System.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// One read of a Discord list: the rows it renders, in order (rows already seen included, so they serve as anchors), and whether the
    /// read saw the list's top and bottom (the scroller's own position, or Discord's empty state; a pager running out proves neither).
    /// Both edges = the whole list as it is now, an empty one included. A list not rendered reads empty with neither edge.
    /// </summary>
    public sealed class ListWindow<T> : List<T>
    {
        public ListWindow() { }
        public ListWindow(IEnumerable<T> rows, bool atTop = false, bool atEnd = false) : base(rows ?? Enumerable.Empty<T>()) { AtTop = atTop; AtEnd = atEnd; }
        public bool AtTop { get; }
        public bool AtEnd { get; }
        public bool Whole => AtTop && AtEnd;
        /// <summary>Worth merging: rows, or a list seen empty from edge to edge.</summary>
        public bool Readable => Count > 0 || Whole;
        public ListWindow<T> With(IEnumerable<T> rows) => new ListWindow<T>(rows, AtTop, AtEnd);
    }
}
