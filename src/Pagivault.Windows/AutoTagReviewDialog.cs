using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Pagivault.Windows
{
    internal sealed class AutoTagReviewDialog : Form
    {
        private sealed class RoleChoice
        {
            internal readonly string Role, Scope;
            internal RoleChoice(string role, string scope = null) { Role = role; Scope = scope; }
            public override string ToString() { return Scope == null ? Role : Role + " (" + Scope + " header)"; }
        }

        private readonly AutoTagReport proposal;
        private readonly Func<int, CancellationToken, Task<Bitmap>> renderPage;
        private readonly TreeView tree;
        private readonly TextBox summary;
        private readonly AutoTagPageCanvas preview;
        private readonly Button up, down, reset, applyRole;
        private readonly ComboBox roles;
        private readonly Dictionary<int, AutoTagRoleChange> roleChanges = new Dictionary<int, AutoTagRoleChange>();
        private readonly Dictionary<int, int[]> original = new Dictionary<int, int[]>();
        private readonly Dictionary<int, int> pageOffsets = new Dictionary<int, int>();
        private TreeNode[] visibleNodes = new TreeNode[0];
        private CancellationTokenSource pendingRender;
        internal Task PageReady { get; private set; }

        internal AutoTagReviewDialog(AutoTagReport proposal, Func<int, CancellationToken, Task<Bitmap>> renderPage)
        {
            this.proposal = proposal;
            this.renderPage = renderPage;
            PageReady = Task.FromResult(0);
            Text = "Review proposed PDF tags";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(945, 665);
            MinimumSize = new Size(555, 460);
            MinimizeBox = false;

            tree = new TreeView { Dock = DockStyle.Left, Width = 268, HideSelection = false,
                AccessibleName = "Proposed tag tree", TabIndex = 1 };
            summary = new TextBox { ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Bottom, Height = 160, AccessibleName = "Proposed structure and review notes", TabIndex = 2 };
            preview = new AutoTagPageCanvas { Dock = DockStyle.Fill };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(9, 6, 9, 0), TabIndex = 3 };
            var roleActions = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(9, 6, 9, 0), TabIndex = 0 };
            roles = new ComboBox { Name = "review-role", DropDownStyle = ComboBoxStyle.DropDownList, Width = 190,
                AccessibleName = "Proposed role for the selected block" };
            applyRole = new Button { Name = "apply-review-role", Text = "&Apply role", AutoSize = true };
            roleActions.Controls.AddRange(new Control[] {
                new Label { Text = "Selected role", AutoSize = true, Margin = new Padding(3, 7, 7, 0) }, roles, applyRole
            });
            var approve = new Button { Text = "Approve and Save As\u2026", AutoSize = true, Enabled = proposal.CanApply,
                DialogResult = DialogResult.OK };
            var close = new Button { Text = proposal.CanApply ? "Cancel" : "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
            up = new Button { Text = "Move &up", AutoSize = true, AccessibleDescription = "Move the selected block earlier. Control+Up." };
            down = new Button { Text = "Move &down", AutoSize = true, AccessibleDescription = "Move the selected block later. Control+Down." };
            reset = new Button { Text = "&Reset review", AutoSize = true };
            actions.Controls.AddRange(new Control[] { up, down, reset, approve, close });
            Controls.Add(preview);
            Controls.Add(new Splitter { Dock = DockStyle.Bottom, Height = 5, MinSize = 100, MinExtra = 120, TabStop = false });
            Controls.Add(summary);
            Controls.Add(new Splitter { Dock = DockStyle.Left, Width = 5, MinSize = 160, MinExtra = 230, TabStop = false });
            Controls.Add(tree);
            Controls.Add(actions);
            Controls.Add(roleActions);
            CancelButton = close;
            ActiveControl = tree;

            up.Click += (sender, args) => MoveBlock(-1);
            down.Click += (sender, args) => MoveBlock(1);
            reset.Click += (sender, args) => ResetTree();
            roles.SelectedIndexChanged += (sender, args) => UpdateRoleAction();
            applyRole.Click += (sender, args) => ApplyRole();
            preview.RegionSelected += index => tree.SelectedNode = visibleNodes[index];
            preview.RegionMoved += (from, to) => MoveBlock(visibleNodes[from], visibleNodes[to].Index);
            tree.KeyDown += (sender, args) =>
            {
                if (args.KeyData != (Keys.Control | Keys.Up) && args.KeyData != (Keys.Control | Keys.Down)) return;
                MoveBlock(args.KeyCode == Keys.Up ? -1 : 1);
                args.SuppressKeyPress = true;
            };
            tree.AfterSelect += (sender, args) =>
            {
                UpdateActions();
                UpdateRoleChoices();
                ScrollToSelection();
                UpdatePagePreview();
            };
            Shown += (sender, args) => UpdatePagePreview();
            ResetTree();
        }

        private void ResetTree()
        {
            tree.BeginUpdate();
            tree.Nodes.Clear();
            original.Clear();
            roleChanges.Clear();
            foreach (var page in proposal.Pages)
            {
                var node = new TreeNode("Page " + page.Page) { Tag = page };
                AddBlocks(node, page.Blocks);
                tree.Nodes.Add(node);
            }
            tree.EndUpdate();
            reset.Enabled = false;
            RefreshSummary();
            if (tree.Nodes.Count != 0)
            {
                tree.SelectedNode = tree.Nodes[0];
                tree.SelectedNode.Expand();
            }
            summary.Select(0, 0);
            summary.ScrollToCaret();
            UpdateActions();
            UpdateRoleChoices();
            UpdatePagePreview();
        }

        private void AddBlocks(TreeNode parent, AutoTagBlock[] blocks)
        {
            if (blocks.Length > 1) original.Add(ParentId(parent), blocks.Select(block => block.OrderId).ToArray());
            foreach (var block in blocks)
            {
                var node = parent.Nodes.Add(BlockLabel(block));
                node.Tag = block;
                AddBlocks(node, block.Children);
            }
        }

        private RoleChoice CurrentRole(AutoTagBlock block)
        {
            AutoTagRoleChange change;
            return roleChanges.TryGetValue(block.OrderId, out change) ?
                new RoleChoice(change.Role, change.Scope) : new RoleChoice(block.Role, block.HeaderScope);
        }

        private string BlockLabel(AutoTagBlock block)
        {
            string label = CurrentRole(block).ToString();
            if (!string.IsNullOrEmpty(block.Text))
                label += "  " + (block.Text.Length > 76 ? block.Text.Substring(0, 76) + "\u2026" : block.Text);
            return label;
        }

        private void UpdateRoleChoices()
        {
            roles.Items.Clear();
            var block = tree.SelectedNode == null ? null : tree.SelectedNode.Tag as AutoTagBlock;
            if (proposal.CanApply && block != null)
            {
                var current = CurrentRole(block);
                foreach (string role in block.AllowedRoles)
                {
                    if (role == "TH")
                        foreach (string scope in new[] { "Column", "Row", "Both" }) roles.Items.Add(new RoleChoice(role, scope));
                    else roles.Items.Add(new RoleChoice(role));
                }
                roles.SelectedIndex = roles.FindStringExact(current.ToString());
            }
            roles.Enabled = roles.Items.Count != 0;
            UpdateRoleAction();
        }

        private void UpdateRoleAction()
        {
            var block = tree.SelectedNode == null ? null : tree.SelectedNode.Tag as AutoTagBlock;
            var choice = roles.SelectedItem as RoleChoice;
            if (!proposal.CanApply || block == null || choice == null)
            {
                applyRole.Enabled = false;
                return;
            }
            var current = CurrentRole(block);
            applyRole.Enabled = choice.Role != current.Role || choice.Scope != current.Scope;
        }

        private void ApplyRole()
        {
            if (!applyRole.Enabled) return;
            var node = tree.SelectedNode;
            var block = (AutoTagBlock)node.Tag;
            var choice = (RoleChoice)roles.SelectedItem;
            if (choice.Role == block.Role && choice.Scope == block.HeaderScope) roleChanges.Remove(block.OrderId);
            else roleChanges[block.OrderId] = new AutoTagRoleChange { Id = block.OrderId, Role = choice.Role, Scope = choice.Scope };
            node.Text = BlockLabel(block);
            reset.Enabled = true;
            RefreshSummary();
            ScrollToSelection();
            UpdateRoleAction();
        }

        private static int ParentId(TreeNode node)
        {
            var page = node.Tag as AutoTagPage;
            return page == null ? ((AutoTagBlock)node.Tag).OrderId : page.OrderParent;
        }

        private bool CanMove(int direction)
        {
            var node = tree.SelectedNode;
            return node != null && CanMoveTo(node, node.Index + direction);
        }

        private bool CanMoveTo(TreeNode node, int destination)
        {
            return proposal.CanApply && node.Parent != null && destination != node.Index &&
                destination >= 0 && destination < node.Parent.Nodes.Count;
        }

        private void UpdateActions()
        {
            up.Enabled = CanMove(-1);
            down.Enabled = CanMove(1);
        }

        private void MoveBlock(int direction)
        {
            var node = tree.SelectedNode;
            if (node != null) MoveBlock(node, node.Index + direction);
        }

        private void MoveBlock(TreeNode node, int index)
        {
            if (!CanMoveTo(node, index)) return;
            var siblings = node.Parent.Nodes;
            bool expanded = node.IsExpanded;
            siblings.Remove(node);
            siblings.Insert(index, node);
            tree.SelectedNode = node;
            if (expanded) node.Expand();
            reset.Enabled = true;
            RefreshSummary();
            ScrollToSelection();
            UpdateActions();
            UpdatePagePreview();
        }

        private void UpdatePagePreview()
        {
            var selected = tree.SelectedNode;
            if (!Visible || selected == null) return;
            var root = selected;
            while (root.Parent != null) root = root.Parent;
            int page = ((AutoTagPage)root.Tag).Page;
            var group = selected.Parent ?? selected;
            visibleNodes = group.Nodes.Cast<TreeNode>().ToArray();
            preview.SetRegions(visibleNodes.Select(node => ((AutoTagBlock)node.Tag).Bounds).ToArray(),
                Array.IndexOf(visibleNodes, selected), proposal.CanApply && visibleNodes.Length > 1);
            if (preview.Page != page) PageReady = LoadPage(page);
        }

        private async Task LoadPage(int page)
        {
            if (pendingRender != null) pendingRender.Cancel();
            var request = new CancellationTokenSource();
            pendingRender = request;
            preview.SetPage(page, null, "Rendering page " + page + "\u2026");
            try
            {
                var raster = await renderPage(page - 1, request.Token);
                if (pendingRender == request && !IsDisposed && !request.IsCancellationRequested)
                    preview.SetPage(page, raster, null);
                else raster.Dispose();
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (pendingRender == request && !IsDisposed)
                    preview.SetPage(page, null, "Page " + page + " could not be rendered.");
            }
            finally
            {
                if (pendingRender == request) pendingRender = null;
                request.Dispose();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && pendingRender != null) pendingRender.Cancel();
            base.Dispose(disposing);
        }

        private void ScrollToSelection()
        {
            var node = tree.SelectedNode;
            if (node == null) return;
            while (node.Parent != null) node = node.Parent;
            int position;
            if (!pageOffsets.TryGetValue(((AutoTagPage)node.Tag).Page, out position)) return;
            summary.Select(position, 0);
            summary.ScrollToCaret();
        }

        private void RefreshSummary()
        {
            var text = new StringBuilder();
            if (proposal.CanApply)
                text.AppendLine("Drag a numbered region to another region in its group. In the tree, use Ctrl+Up or Ctrl+Down.");
            foreach (string note in proposal.Notes) text.AppendLine(note);
            if (proposal.ArtifactSuggestions.Length != 0)
            {
                text.AppendLine().AppendLine("Review repeated margin text as possible artifacts. The proposal treats this text as content.");
                foreach (var suggestion in proposal.ArtifactSuggestions)
                    text.Append(suggestion.Position).Append(" on pages ").Append(string.Join(", ", suggestion.Pages))
                        .Append("  ").AppendLine(suggestion.Text);
            }
            pageOffsets.Clear();
            foreach (TreeNode node in tree.Nodes)
            {
                var page = (AutoTagPage)node.Tag;
                text.AppendLine();
                pageOffsets.Add(page.Page, text.Length);
                text.Append("Page ").AppendLine(page.Page.ToString());
                foreach (string note in page.Notes) text.AppendLine(note);
                AppendBlocks(text, node.Nodes, 0);
            }
            summary.Text = text.ToString();
        }

        private void AppendBlocks(StringBuilder text, TreeNodeCollection nodes, int depth)
        {
            foreach (TreeNode node in nodes)
            {
                var block = (AutoTagBlock)node.Tag;
                text.Append(' ', depth * 2).Append(CurrentRole(block));
                if (!string.IsNullOrEmpty(block.Text)) text.Append("  ").Append(block.Text);
                text.AppendLine();
                AppendBlocks(text, node.Nodes, depth + 1);
            }
        }

        internal AutoTagReviewPlan ChangedReview()
        {
            var groups = new List<AutoTagSiblingOrder>();
            CollectChangedOrder(tree.Nodes, groups);
            return groups.Count == 0 && roleChanges.Count == 0 ? null :
                new AutoTagReviewPlan { Basis = proposal.OrderBasis, Groups = groups.ToArray(), Roles = roleChanges.Values.ToArray() };
        }

        private void CollectChangedOrder(TreeNodeCollection nodes, List<AutoTagSiblingOrder> groups)
        {
            foreach (TreeNode node in nodes)
            {
                int parent = ParentId(node);
                int[] defaultOrder;
                if (original.TryGetValue(parent, out defaultOrder))
                {
                    var order = node.Nodes.Cast<TreeNode>().Select(child => ((AutoTagBlock)child.Tag).OrderId).ToArray();
                    if (!defaultOrder.SequenceEqual(order)) groups.Add(new AutoTagSiblingOrder { Parent = parent, Children = order });
                }
                CollectChangedOrder(node.Nodes, groups);
            }
        }
    }
}
