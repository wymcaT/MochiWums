using System;
using System.Drawing;
using System.Windows.Forms;

namespace MochiCatPet
{
    public sealed class SoftnessSliderForm : Form
    {
        private readonly TrackBar _trackBar;
        private readonly Label _valueLabel;
        private readonly Action<int> _onChanged;
        private readonly Action _onTestPoke;
        private bool _suppressEvent;

        public SoftnessSliderForm(
            string title,
            int initialPercent,
            Action<int> onChanged,
            Action onTestPoke,
            Point anchorScreenPos,
            Rectangle monitorWorkArea)
        {
            _onChanged = onChanged;
            _onTestPoke = onTestPoke;

            Text = title;
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.FromArgb(250, 251, 255);
            Font = new Font("Microsoft YaHei UI", 9.5f);
            ClientSize = new Size(340, 178);

            // Clamp neatly inside current monitor around the cursor
            int x = anchorScreenPos.X - Width / 2;
            int y = anchorScreenPos.Y - Height / 2;
            if (x < monitorWorkArea.Left + 12) x = monitorWorkArea.Left + 12;
            if (y < monitorWorkArea.Top + 12) y = monitorWorkArea.Top + 12;
            if (x + Width > monitorWorkArea.Right - 12) x = monitorWorkArea.Right - Width - 12;
            if (y + Height > monitorWorkArea.Bottom - 12) y = monitorWorkArea.Bottom - Height - 12;
            Location = new Point(x, y);

            initialPercent = PetSettings.ClampSoftness(initialPercent);

            _valueLabel = new Label();
            _valueLabel.AutoSize = false;
            _valueLabel.Bounds = new Rectangle(16, 12, 308, 30);
            _valueLabel.Font = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Bold);
            _valueLabel.ForeColor = Color.FromArgb(36, 44, 68);
            _valueLabel.TextAlign = ContentAlignment.MiddleCenter;
            Controls.Add(_valueLabel);

            _trackBar = new TrackBar();
            _trackBar.Bounds = new Rectangle(14, 46, 312, 42);
            _trackBar.Minimum = 0;
            _trackBar.Maximum = 100;
            _trackBar.TickFrequency = 10;
            _trackBar.SmallChange = 1;
            _trackBar.LargeChange = 5;
            _trackBar.Value = initialPercent;
            _trackBar.BackColor = BackColor;
            _trackBar.ValueChanged += delegate(object s, EventArgs e)
            {
                if (_suppressEvent) return;
                UpdateLabel(_trackBar.Value);
                if (_onChanged != null) _onChanged(_trackBar.Value);
            };
            Controls.Add(_trackBar);

            Label leftLbl = new Label();
            leftLbl.Text = "0% 紧实高弹";
            leftLbl.Bounds = new Rectangle(16, 86, 110, 18);
            leftLbl.Font = new Font("Microsoft YaHei UI", 8.2f);
            leftLbl.ForeColor = Color.FromArgb(110, 120, 145);
            Controls.Add(leftLbl);

            Label rightLbl = new Label();
            rightLbl.Text = "100% 极限软";
            rightLbl.Bounds = new Rectangle(214, 86, 110, 18);
            rightLbl.Font = new Font("Microsoft YaHei UI", 8.2f);
            rightLbl.ForeColor = Color.FromArgb(110, 120, 145);
            rightLbl.TextAlign = ContentAlignment.TopRight;
            Controls.Add(rightLbl);

            // Quick preset buttons
            int[] presets = new int[] { 20, 55, 85, 100 };
            string[] labels = new string[] { "20% 果冻", "55% 麻薯", "85% 布丁", "100% 史莱姆" };
            int btnW = 73;
            for (int i = 0; i < presets.Length; i++)
            {
                int pct = presets[i];
                Button b = new Button();
                b.Text = labels[i];
                b.Bounds = new Rectangle(16 + i * (btnW + 5), 110, btnW, 27);
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderColor = Color.FromArgb(204, 214, 232);
                b.BackColor = Color.White;
                b.Font = new Font("Microsoft YaHei UI", 8.2f);
                b.Click += delegate(object s, EventArgs e)
                {
                    SetPercent(pct, true);
                };
                Controls.Add(b);
            }

            Button btnPoke = new Button();
            btnPoke.Text = "戳一下试手感";
            btnPoke.Bounds = new Rectangle(16, 144, 146, 26);
            btnPoke.FlatStyle = FlatStyle.Flat;
            btnPoke.FlatAppearance.BorderColor = Color.FromArgb(130, 182, 245);
            btnPoke.BackColor = Color.FromArgb(236, 246, 255);
            btnPoke.ForeColor = Color.FromArgb(32, 86, 162);
            btnPoke.Font = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Bold);
            btnPoke.Click += delegate(object s, EventArgs e)
            {
                if (_onTestPoke != null) _onTestPoke();
            };
            Controls.Add(btnPoke);

            Button btnDone = new Button();
            btnDone.Text = "完成";
            btnDone.Bounds = new Rectangle(178, 144, 146, 26);
            btnDone.FlatStyle = FlatStyle.Flat;
            btnDone.FlatAppearance.BorderColor = Color.FromArgb(196, 204, 220);
            btnDone.BackColor = Color.White;
            btnDone.Font = new Font("Microsoft YaHei UI", 8.8f);
            btnDone.Click += delegate(object s, EventArgs e)
            {
                Close();
            };
            Controls.Add(btnDone);

            UpdateLabel(initialPercent);
        }

        private void SetPercent(int pct, bool notify)
        {
            pct = PetSettings.ClampSoftness(pct);
            _suppressEvent = !notify;
            _trackBar.Value = pct;
            _suppressEvent = false;
            UpdateLabel(pct);
            if (notify && _onChanged != null) _onChanged(pct);
        }

        private void UpdateLabel(int pct)
        {
            _valueLabel.Text = string.Format("软度：{0}%  ·  {1}", pct, PetSettings.DescribeSoftness(pct));
        }
    }
}
