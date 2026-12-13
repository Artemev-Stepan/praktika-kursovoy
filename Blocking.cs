using System;
using System.Windows.Forms;

namespace concept_FabricaStore
{
    /// <summary>Временная блокировка входа после повторного неверного ввода кода.</summary>
    public partial class Blocking : Form
    {
        private readonly Timer timer = new Timer { Interval = 1000 };
        private int secondsLeft;

        public Blocking() : this(10) { }

        public Blocking(int seconds)
        {
            InitializeComponent();
            secondsLeft = seconds;
            Text = "Блокировка входа";
            ControlBox = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            label2.Text = "Код с картинки трижды введён неверно.";
            label2.Left = (ClientSize.Width - label2.Width) / 2;
            ShowCountdown();
            timer.Tick += (s, e) =>
            {
                secondsLeft--;
                if (secondsLeft <= 0) { timer.Stop(); Close(); return; }
                ShowCountdown();
            };
            Shown += (s, e) => timer.Start();
            // Alt+F4 не снимает блокировку досрочно.
            FormClosing += (s, e) => { if (secondsLeft > 0 && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
            FormClosed += (s, e) => timer.Dispose();
        }

        private void ShowCountdown()
        {
            label1.Text = "Блокировка на " + secondsLeft + " сек.";
            label1.Left = (ClientSize.Width - label1.Width) / 2;
        }
    }
}
