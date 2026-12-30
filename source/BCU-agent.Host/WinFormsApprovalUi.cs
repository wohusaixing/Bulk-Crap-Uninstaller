/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Drawing;
using System.Windows.Forms;

namespace BCU_agent.Host;

public sealed class WinFormsApprovalUi : IHostApprovalUi
{
    public bool Confirm(ActionProposal proposal)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var form = new ApprovalForm(proposal);
        return form.ShowDialog() == DialogResult.OK;
    }

    private sealed class ApprovalForm : Form
    {
        public ApprovalForm(ActionProposal proposal)
        {
            Text = "BCU protected action — review required";
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 10f);
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            MinimizeBox = false;
            MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ShowInTaskbar = true;
            Width = 860;
            Height = 720;

            var header = new Label
            {
                Text = proposal.Title,
                AutoSize = false,
                Dock = DockStyle.Top,
                Height = 48,
                Font = new Font("Segoe UI", 15f, FontStyle.Bold),
                Padding = new Padding(18, 12, 18, 4)
            };
            var facts = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                Text = BuildText(proposal),
                Padding = new Padding(12)
            };
            var cancel = new Button { Text = "Cancel — change nothing", DialogResult = DialogResult.Cancel, AutoSize = true, Anchor = AnchorStyles.Right };
            var confirm = new Button { Text = "Confirm this exact action", DialogResult = DialogResult.OK, AutoSize = true, Anchor = AnchorStyles.Right };
            confirm.BackColor = Color.FromArgb(180, 35, 35);
            confirm.ForeColor = Color.White;
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 60, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(confirm);
            AcceptButton = cancel;
            CancelButton = cancel;
            Controls.Add(facts);
            Controls.Add(buttons);
            Controls.Add(header);
        }

        private static string BuildText(ActionProposal proposal)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var fact in proposal.Facts)
                sb.AppendLine(fact.Label + ": " + fact.Value);
            sb.AppendLine().AppendLine("WHAT WILL HAPPEN");
            foreach (var item in proposal.Consequences)
                sb.AppendLine("• " + item);
            sb.AppendLine().AppendLine("LIMITS AND WARNINGS");
            foreach (var item in proposal.Warnings)
                sb.AppendLine("• " + item);
            sb.AppendLine().AppendLine("Only this displayed action is approved. There is no remember-my-choice or silent mode.");
            sb.AppendLine("The AI/requester cannot approve. Cancel is the default button.");
            return sb.ToString();
        }
    }
}
