using System.Collections.Generic;
using System.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// One destination row of Discord's forward modal ("Forward To", both tiers): what is typed into its search and how its row is recognized.
    /// Web rows carry `data-list-item-id="forward-modal___&lt;id&gt;"` (a channel's or group DM's id, a person's user id for a 1:1 DM); Discord Desktop's
    /// rows carry no id in UIA, only their label "&lt;name&gt;, &lt;username | server | parent channel | the group's members&gt;" (aria-label = UIA name).
    /// </summary>
    public sealed class ForwardTarget
    {
        /// <summary>The web row's id; null when unknown (a person whose user id was never seen).</summary>
        public string RowId { get; set; }
        /// <summary>Typed into the modal's search when the row is not listed: a username, a channel's or group's name.</summary>
        public string Query { get; set; }
        /// <summary>The row's whole label "&lt;name&gt;, &lt;username | server | parent&gt;"; null for a group DM.</summary>
        public string Label { get; set; }
        /// <summary>A group DM's name: its label is "&lt;name&gt;, &lt;members…&gt;".</summary>
        public string Group { get; set; }
        public override string ToString() => RowId ?? Label ?? Group;
    }

    public static class Forward
    {
        public const int None = -1, Ambiguous = -2;
        /// <summary>
        /// The one row for `t`: by id where rows carry ids and the target has one, else by its exact label (a group: by its name before ", ").
        /// `None` when no row matches, `Ambiguous` when several do; never a guess.
        /// </summary>
        public static int Pick(IList<string> labels, IList<string> ids, ForwardTarget t)
        {
            if (t == null || labels == null) return None;
            List<int> hits;
            if (t.RowId != null && ids != null && ids.Any(x => !string.IsNullOrEmpty(x))) hits = Enumerable.Range(0, labels.Count).Where(i => i < ids.Count && ids[i] == t.RowId).ToList();
            else if (t.Label != null) hits = Enumerable.Range(0, labels.Count).Where(i => labels[i] == t.Label).ToList();
            else if (t.Group != null) hits = Enumerable.Range(0, labels.Count).Where(i => labels[i] != null && labels[i].StartsWith(t.Group + ", ")).ToList();
            else return None;
            return hits.Count == 1 ? hits[0] : hits.Count == 0 ? None : Ambiguous;
        }
    }
}
