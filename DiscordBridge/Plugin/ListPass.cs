using System;
using System.Collections.Generic;
using System.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// The only proof that a row left one of Discord's lists: the whole list seen, in one window (both edges) or in a pass of overlapping
    /// windows from its top to its bottom (our pages, the owner's scrolling seen by the poll). A window that shares no row with the pass so far
    /// and is not at the top leaves a gap: the pass ends there. `Scope` = the list read (a server's channels, a Friends tab): another scope
    /// starts over. A row Discord moved above the pass while it ran (a DM's new message) is missed by it and comes back with the next read
    /// at the top.
    /// </summary>
    internal sealed class ListPass<T>
    {
        private readonly Func<T, string> _key;
        private List<T> _rows;
        private string _scope;
        public ListPass(Func<T, string> key) { _key = key; }
        /// <summary>True right after a window completed a pass: the list as Discord has it now was proven (stored lists then follow it).</summary>
        public bool Proved { get; private set; }
        public void Reset() { _rows = null; _scope = null; Proved = false; }
        /// <summary>The pass's rows so far (re-keyed with the shown list: a desktop `user:` row that learned its snowflake is one person).</summary>
        public IList<T> Rows => _rows ?? (IList<T>)new T[0];

        /// <summary>`window` joins the pass; the whole list once the pass reached the bottom, else null.</summary>
        public List<T> Add(string scope, ListWindow<T> window)
        {
            Proved = false;
            if (!window.Readable) { _rows = null; return null; }   // the list not rendered: what it showed meanwhile is unknown
            if (scope != _scope) { _scope = scope; _rows = null; }
            var rows = window.GroupBy(_key).Select(g => g.Last()).ToList();
            if (window.AtTop) _rows = rows;
            else if (_rows != null)
            {
                var keys = new HashSet<string>(rows.Select(_key));
                var at = _rows.FindIndex(r => keys.Contains(_key(r)));
                // the pass's rows before the window's first shared row, then the window: a row between them that the window lacks is gone
                _rows = at < 0 ? null : _rows.Take(at).Where(r => !keys.Contains(_key(r))).Concat(rows).ToList();
            }
            if (_rows == null || !window.AtEnd) return null;
            Proved = true;
            return _rows.ToList();
        }
    }
}
