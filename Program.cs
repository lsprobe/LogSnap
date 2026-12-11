using System;
using System.Windows.Forms;

namespace ITDiagnosticsTool
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var startup = new Forms.StartupDialog();
            if (startup.ShowDialog() != DialogResult.OK)
                return;

            Application.Run(new Forms.MainForm(startup.SelectedMode, startup.Settings));
        }
    }
}
