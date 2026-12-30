/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Drawing;
using System.Text;
using System.Windows.Forms;
using BCU_agent.Shared;

namespace BCU_agent.Host;

/// <summary>
/// Host-owned cleanup candidate review. It shows the real candidate list and evidence, starts
/// from the shared default policy, lets the user adjust only supported items, and returns only
/// the final selection. The host independently validates the returned selection before moving.
/// </summary>
public sealed class WinFormsCleanupReviewUi : ICleanupReviewUi
{
    public IReadOnlyList<CleanupCandidate>? Review(CleanupReviewProposal proposal)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var form = new CleanupReviewForm(proposal);
        return form.ShowDialog() == DialogResult.OK ? form.SelectedCandidates : null;
    }

    private sealed class CleanupReviewForm : Form
    {
        private readonly CleanupReviewProposal _proposal;
        private readonly CheckedListBox _list = new();
        private readonly TextBox _details = new();
        private readonly Button _cancel = new();
        private readonly Button _execute = new();
        private bool _initialising;

        public CleanupReviewForm(CleanupReviewProposal proposal)
        {
            _proposal = proposal;
            Text = "BCU protected host — review leftover cleanup candidates";
            Font = new Font("Segoe UI", 10f);
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            MinimizeBox = false;
            MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            Width = 1080;
            Height = 720;

            var header = new Label
            {
                Text = "Review cleanup for: " + proposal.ApplicationDisplayName,
                Dock = DockStyle.Top,
                Height = 54,
                Font = new Font("Segoe UI", 15f, FontStyle.Bold),
                Padding = new Padding(16, 12, 16, 4)
            };
            var note = new Label
            {
                Text = "Checked items only. Good/VeryGood supported items start checked; questionable items start unchecked. Unsupported and hard-protected (shared/still-used/executable-present/Store-managed) items are visible but cannot be checked. Cancel is the default.",
                Dock = DockStyle.Top,
                Height = 46,
                Padding = new Padding(16, 4, 16, 4)
            };

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
            _list.Dock = DockStyle.Fill;
            _list.CheckOnClick = true;
            _list.IntegralHeight = false;
            _list.DisplayMember = nameof(CandidateRow.Text);
            _initialising = true;
            foreach (var candidate in proposal.Candidates)
            {
                var prefix = candidate.ReviewState == CleanupReviewState.Unsupported ? "[UNSUPPORTED] "
                    : candidate.ReviewState == CleanupReviewState.Blocked ? "[BLOCKED — cannot select] "
                    : candidate.ReviewState == CleanupReviewState.ReviewRequired ? "[REVIEW, unchecked] " : "[DEFAULT, checked] ";
                var index = _list.Items.Add(new CandidateRow(candidate, prefix + candidate.DisplayName));
                if (candidate.ReviewState == CleanupReviewState.DefaultSelected)
                    _list.SetItemChecked(index, true);
            }
            _initialising = false;
            _list.ItemCheck += OnItemCheck;
            _list.SelectedIndexChanged += (_, _) => ShowDetails();
            split.Panel1.Controls.Add(_list);

            _details.Dock = DockStyle.Fill;
            _details.Multiline = true;
            _details.ReadOnly = true;
            _details.ScrollBars = ScrollBars.Vertical;
            _details.BackColor = Color.White;
            _details.Font = new Font("Consolas", 9.5f);
            _details.Text = "Select a candidate to inspect its evidence.";
            split.Panel2.Controls.Add(_details);

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 62,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(12)
            };
            _cancel.Text = "Cancel cleanup — move nothing";
            _cancel.DialogResult = DialogResult.Cancel;
            _cancel.AutoSize = true;
            _execute.Text = "Clean checked supported items";
            _execute.AutoSize = true;
            _execute.Click += OnExecuteClick;
            buttons.Controls.Add(_cancel);
            buttons.Controls.Add(_execute);
            AcceptButton = _cancel;
            CancelButton = _cancel;

            Controls.Add(split);
            Controls.Add(buttons);
            Controls.Add(note);
            Controls.Add(header);
            Shown += (_, _) =>
            {
                split.SplitterDistance = Math.Max(620, (int)(split.Width * 0.62));
                if (_list.Items.Count > 0) _list.SelectedIndex = 0;
            };
        }

        public IReadOnlyList<CleanupCandidate> SelectedCandidates =>
            _list.CheckedIndices.Cast<int>().Select(i => ((CandidateRow)_list.Items[i]).Candidate).ToList();

        private void OnItemCheck(object? sender, ItemCheckEventArgs e)
        {
            if (_initialising || e.Index < 0) return;
            var candidate = ((CandidateRow)_list.Items[e.Index]).Candidate;
            if (e.NewValue == CheckState.Checked && !CleanupCandidatePolicy.CanUserSelect(candidate.ReviewState))
                e.NewValue = CheckState.Unchecked;
        }

        private void OnExecuteClick(object? sender, EventArgs e)
        {
            var selected = SelectedCandidates;
            if (selected.Any(x => !CleanupCandidatePolicy.CanUserSelect(x.ReviewState) || x.Evidence.Any(e => e.IsHardProtection)))
            {
                MessageBox.Show(this, "One or more selected items are unsupported or hard-protected and cannot be cleaned. Nothing was changed.",
                    "BCU protected host — blocked selection", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (selected.Any(x => x.ReviewState == CleanupReviewState.ReviewRequired))
            {
                var question = MessageBox.Show(this,
                    "You explicitly checked one or more items that are NOT default-selected. They may be low-confidence or have negative evidence. Move only the checked items?",
                    "BCU protected host — confirm review items", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (question != DialogResult.Yes) return;
            }
            DialogResult = DialogResult.OK;
            Close();
        }

        private void ShowDetails()
        {
            if (_list.SelectedItem is not CandidateRow row)
            {
                _details.Text = "Select a candidate to inspect its evidence.";
                return;
            }
            var c = row.Candidate;
            var sb = new StringBuilder();
            sb.AppendLine(c.DisplayName).AppendLine(new string('─', Math.Min(96, Math.Max(24, c.DisplayName.Length))));
            sb.AppendLine("Type            : " + c.Kind);
            sb.AppendLine("Upstream kind   : " + c.KindName);
            sb.AppendLine("Confidence      : " + c.Confidence);
            sb.AppendLine("Default state   : " + c.ReviewState);
            sb.AppendLine("Supported type  : " + c.SupportedCleanupType);
            sb.AppendLine("Reason          : " + c.ReviewReason);
            if (c.TargetPath != null) sb.AppendLine((c.Kind is CleanupKind.RegistryKey or CleanupKind.RegistryValue ? "Registry target : " : "Target path     : ") + c.TargetPath.Replace('\0', ' '));
            sb.AppendLine().AppendLine("EVIDENCE");
            foreach (var part in c.Evidence)
                sb.AppendLine((part.Change >= 0 ? "+" : "") + part.Change + "  " + part.Reason);
            if (c.ReviewState == CleanupReviewState.Unsupported)
                sb.AppendLine().AppendLine("This item cannot be cleaned by this host and cannot be checked. It remains visible so you know what was found and not covered.");
            else if (c.ReviewState == CleanupReviewState.Blocked)
                sb.AppendLine().AppendLine("Hard protection evidence says this item is shared, still used, contains executable content or is Store-managed. It cannot be checked and the host rejects any forged selection; user confirmation cannot override this protection.");
            else if (c.ReviewState == CleanupReviewState.ReviewRequired)
                sb.AppendLine().AppendLine("This item is not checked by default. You may check it only after reviewing the negative or low-confidence evidence; the host will still reject it if its identity is unsafe or changed.");
            _details.Text = sb.ToString();
        }

        private sealed record CandidateRow(CleanupCandidate Candidate, string Text);
    }
}
