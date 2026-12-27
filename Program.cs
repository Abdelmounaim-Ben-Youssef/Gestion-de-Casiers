using System;
using System.Threading;
using System.Windows.Forms;

namespace GestionCasiers
{
    static class Program
    {
        /// <summary>
        /// Point d'entrée principal de l'application.
        /// </summary>
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Affiche un message au lieu de fermer l'application en cas d'erreur imprévue.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
                MessageBox.Show(
                    "Une erreur inattendue s'est produite :\n\n" + e.Exception.Message,
                    "Gestion des casiers",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);

            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                MessageBox.Show(
                    "Une erreur grave s'est produite :\n\n" + (ex != null ? ex.Message : "Erreur inconnue"),
                    "Gestion des casiers",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            };

            Application.Run(new Form1());
        }
    }
}
