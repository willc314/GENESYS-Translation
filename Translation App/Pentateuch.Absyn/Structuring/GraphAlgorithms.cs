#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pentateuch.Absyn.Structuring
{
    /// <summary>
    /// Orderings, dominators, cycles. Everything iterates in the order of its
    /// inputs, so results do not vary from run to run (NFR-4).
    /// </summary>
    public static class GraphAlgorithms
    {
        public static List<string> ReversePostorder(string entry, Func<string, List<string>> successors)
        {
            var seen = new HashSet<string> { entry };
            var post = new List<string>();
            var stack = new Stack<KeyValuePair<string, IEnumerator<string>>>();
            stack.Push(new KeyValuePair<string, IEnumerator<string>>(entry, successors(entry).GetEnumerator()));
            while (stack.Count > 0)
            {
                var top = stack.Peek();
                var advanced = false;
                while (top.Value.MoveNext())
                {
                    var s = top.Value.Current;
                    if (seen.Add(s))
                    {
                        stack.Push(new KeyValuePair<string, IEnumerator<string>>(s, successors(s).GetEnumerator()));
                        advanced = true;
                        break;
                    }
                }
                if (!advanced)
                {
                    post.Add(top.Key);
                    stack.Pop();
                }
            }
            post.Reverse();
            return post;
        }

        /// <summary>
        /// Edges that close a cycle in a depth-first walk: (source, target) with the
        /// target still open.
        /// </summary>
        public static List<KeyValuePair<string, string>> RetreatingEdges(string entry, Func<string, List<string>> successors)
        {
            var onStack = new HashSet<string> { entry };
            var seen = new HashSet<string> { entry };
            var result = new List<KeyValuePair<string, string>>();
            var stack = new Stack<KeyValuePair<string, IEnumerator<string>>>();
            stack.Push(new KeyValuePair<string, IEnumerator<string>>(entry, successors(entry).GetEnumerator()));
            while (stack.Count > 0)
            {
                var top = stack.Peek();
                var advanced = false;
                while (top.Value.MoveNext())
                {
                    var s = top.Value.Current;
                    if (onStack.Contains(s))
                    {
                        result.Add(new KeyValuePair<string, string>(top.Key, s));
                    }
                    else if (seen.Add(s))
                    {
                        onStack.Add(s);
                        stack.Push(new KeyValuePair<string, IEnumerator<string>>(s, successors(s).GetEnumerator()));
                        advanced = true;
                        break;
                    }
                }
                if (!advanced)
                {
                    onStack.Remove(top.Key);
                    stack.Pop();
                }
            }
            return result;
        }

        /// <summary>
        /// Tarjan's algorithm, iterative. Components come out in reverse topological
        /// order.
        /// </summary>
        public static List<List<string>> StronglyConnected(IEnumerable<string> nodes, Func<string, List<string>> successors)
        {
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            var low = new Dictionary<string, int>(StringComparer.Ordinal);
            var on = new HashSet<string>();
            var stack = new Stack<string>();
            var result = new List<List<string>>();
            var counter = 0;
            foreach (var root in nodes)
            {
                if (index.ContainsKey(root)) continue;
                var work = new Stack<KeyValuePair<string, IEnumerator<string>>>();
                index[root] = low[root] = counter++;
                stack.Push(root);
                on.Add(root);
                work.Push(new KeyValuePair<string, IEnumerator<string>>(root, successors(root).GetEnumerator()));
                while (work.Count > 0)
                {
                    var top = work.Peek();
                    var node = top.Key;
                    var advanced = false;
                    while (top.Value.MoveNext())
                    {
                        var s = top.Value.Current;
                        if (!index.ContainsKey(s))
                        {
                            index[s] = low[s] = counter++;
                            stack.Push(s);
                            on.Add(s);
                            work.Push(new KeyValuePair<string, IEnumerator<string>>(s, successors(s).GetEnumerator()));
                            advanced = true;
                            break;
                        }
                        if (on.Contains(s)) low[node] = Math.Min(low[node], index[s]);
                    }
                    if (advanced) continue;
                    work.Pop();
                    if (work.Count > 0)
                    {
                        var parent = work.Peek().Key;
                        low[parent] = Math.Min(low[parent], low[node]);
                    }
                    if (low[node] == index[node])
                    {
                        var component = new List<string>();
                        while (true)
                        {
                            var w = stack.Pop();
                            on.Remove(w);
                            component.Add(w);
                            if (w == node) break;
                        }
                        component.Reverse();
                        result.Add(component);
                    }
                }
            }
            return result;
        }

        /// <summary>
        /// Nodes reachable from start without passing through a stop node. The start is
        /// always included, stop nodes never are.
        /// </summary>
        public static List<string> Reach(string start, Func<string, List<string>> successors, ICollection<string> stop = null)
        {
            var seen = new HashSet<string> { start };
            var order = new List<string> { start };
            var work = new Stack<string>();
            work.Push(start);
            while (work.Count > 0)
            {
                var n = work.Pop();
                foreach (var s in successors(n))
                {
                    if ((stop != null && stop.Contains(s)) || !seen.Add(s)) continue;
                    order.Add(s);
                    work.Push(s);
                }
            }
            return order;
        }
    }

    /// <summary>
    /// Immediate dominators of every node reachable from a root (Cooper, Harvey,
    /// Kennedy).
    /// </summary>
    public sealed class DominatorTree
    {
        private readonly Dictionary<string, string> idom = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> depth = new Dictionary<string, int>(StringComparer.Ordinal);

        public DominatorTree(string root, Func<string, List<string>> successors)
        {
            Root = root;
            var order = GraphAlgorithms.ReversePostorder(root, successors);
            Order = order;
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < order.Count; i++) index[order[i]] = i;
            var preds = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var n in order) preds[n] = new List<string>();
            foreach (var n in order)
                foreach (var s in successors(n))
                    if (preds.ContainsKey(s)) preds[s].Add(n);

            var doms = new Dictionary<string, string>(StringComparer.Ordinal) { { root, root } };
            var changed = true;
            while (changed)
            {
                changed = false;
                for (var i = 1; i < order.Count; i++)
                {
                    var n = order[i];
                    string candidate = null;
                    foreach (var p in preds[n])
                    {
                        if (!doms.ContainsKey(p)) continue;
                        candidate = candidate == null ? p : Intersect(doms, index, p, candidate);
                    }
                    string current;
                    doms.TryGetValue(n, out current);
                    if (current != candidate)
                    {
                        doms[n] = candidate;
                        changed = true;
                    }
                }
            }
            foreach (var n in order)
            {
                idom[n] = n == root ? null : doms[n];
                depth[n] = n == root ? 0 : depth[doms[n]] + 1;
            }
        }

        public string Root { get; }
        public IReadOnlyList<string> Order { get; }

        private static string Intersect(Dictionary<string, string> doms, Dictionary<string, int> index, string a, string b)
        {
            while (a != b)
            {
                while (index[a] > index[b]) a = doms[a];
                while (index[b] > index[a]) b = doms[b];
            }
            return a;
        }

        public bool Contains(string node) { return depth.ContainsKey(node); }

        /// <summary>
        /// Immediate dominator, null for the root and for nodes outside the tree.
        /// </summary>
        public string ImmediateDominator(string node)
        {
            string result;
            return idom.TryGetValue(node, out result) ? result : null;
        }

        /// <summary>True when a dominates b. Every node dominates itself.</summary>
        public bool Dominates(string a, string b)
        {
            if (!depth.ContainsKey(a) || !depth.ContainsKey(b)) return false;
            while (depth[b] > depth[a]) b = idom[b];
            return a == b;
        }

        public string NearestCommonAncestor(string a, string b)
        {
            while (a != b)
            {
                if (depth[a] >= depth[b]) a = idom[a];
                else b = idom[b];
            }
            return a;
        }

        public string NearestCommonAncestor(IEnumerable<string> nodes)
        {
            string result = null;
            foreach (var n in nodes)
            {
                if (!depth.ContainsKey(n)) continue;
                result = result == null ? n : NearestCommonAncestor(result, n);
            }
            return result;
        }
    }
}
