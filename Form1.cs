using System;
using System.Data;
using System.Drawing;
using System.Linq;
using System.IO.Ports;
using System.Windows.Forms;
using MySql.Data.MySqlClient;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Text;
using System.IO;
using System.Security.Cryptography;

namespace GestionCasiers
{
    public partial class Form1 : Form
    {
        // Chaîne de connexion globale
        public static string connectionString = "";
        private SerialPort portRFID;

        public Form1()
        {
            InitializeComponent();
            ChargerParametres();
            InitRFID();
            StartRfidValidationServer();

            // Ne plus planter si un combo cell est invalide
            dataGridView1.DataError += (s, e) => e.ThrowException = false;

            // Prépare le DataGridView d’affectation (masqué par défaut)
            dataGridView1.Visible = false;
            dataGridView1.AllowUserToAddRows = false;
            dataGridView1.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;

            // Commit immédiat des changements de combo
            dataGridView1.CurrentCellDirtyStateChanged += DataGridView1_CurrentCellDirtyStateChanged;
            dataGridView1.CellValueChanged += DataGridView1_CellValueChanged;

            // Lancement de l'affectation
            affectationToolStripMenuItem.Click += affectationToolStripMenuItem_Click;


        }

        private void StartRfidValidationServer()
        {
            Thread tcpThread = new Thread(() =>
            {
                TcpListener server;
                try
                {
                    server = new TcpListener(IPAddress.Any, 81);
                    server.Start();
                }
                catch (Exception ex)
                {
                    // Port 81 déjà utilisé : l'application reste utilisable.
                    Console.WriteLine("Serveur TCP RFID indisponible : " + ex.Message);
                    return;
                }

                Console.WriteLine("Serveur TCP RFID en écoute sur le port 81...");

                while (true)
                {
                    try
                    {
                        using (var client = server.AcceptTcpClient())
                        using (var stream = client.GetStream())
                        using (var reader = new StreamReader(stream))
                        using (var writer = new StreamWriter(stream) { AutoFlush = true })
                        {
                            // 1) on lit le tag
                            string tag = reader.ReadLine()?.Trim();
                            if (string.IsNullOrEmpty(tag))
                                continue;

                            // 2) on récupère l'IP distante
                            string remoteIp = ((IPEndPoint)client.Client.RemoteEndPoint)
                                                  .Address.ToString();
                            Console.WriteLine($"Tag reçu : {tag} (depuis {remoteIp})");

                            // 3) on vérifie tag + IP
                            bool autorise = IsTagAutorise(tag, remoteIp);

                            writer.WriteLine(autorise ? "1" : "0");
                            Console.WriteLine($"Réponse envoyée : {(autorise ? "1" : "0")}");
                        }
                    }
                    catch (Exception ex)
                    {
                        // Un client qui se déconnecte ne doit pas arrêter le serveur.
                        Console.WriteLine("Erreur client TCP RFID : " + ex.Message);
                    }
                }
            });
            tcpThread.IsBackground = true;
            tcpThread.Start();
        }


        // Nouvelle signature, on passe l'IP de la centrale
        private bool IsTagAutorise(string tag, string ip)
        {
            try
            {
                using (var conn = new MySqlConnection(connectionString))
                {
                    conn.Open();
                    const string sql = @"
                SELECT COUNT(*) 
                  FROM Centrales 
                 WHERE TagRFID = @tag 
                   AND IP      = @ip";
                    using (var cmd = new MySqlCommand(sql, conn))
                    {
                        cmd.Parameters.AddWithValue("@tag", tag);
                        cmd.Parameters.AddWithValue("@ip", ip);
                        long count = (long)cmd.ExecuteScalar();
                        return count > 0;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Erreur vérification tag+IP : " + ex.Message);
                return false;
            }
        }


        // Dossier et fichier de configuration locale (mot de passe chiffré pour l'utilisateur Windows).
        private static readonly string DossierConfig = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GestionCasiers");
        private static readonly string FichierConfig = Path.Combine(DossierConfig, "connexion.cfg");

        private static string ConstruireChaine(string host, string db, string user, string pwd)
        {
            var builder = new MySqlConnectionStringBuilder
            {
                Server = host,
                Database = db,
                UserID = user,
                Password = pwd,
                CharacterSet = "utf8mb4"
            };
            return builder.ConnectionString;
        }

        // Recharge la connexion enregistrée au démarrage.
        private void ChargerParametres()
        {
            try
            {
                if (!File.Exists(FichierConfig))
                    return;

                string host = "", db = "", user = "", pwdChiffre = "";
                foreach (var ligne in File.ReadAllLines(FichierConfig))
                {
                    int sep = ligne.IndexOf('=');
                    if (sep <= 0) continue;
                    string cle = ligne.Substring(0, sep).Trim();
                    string valeur = ligne.Substring(sep + 1).Trim();
                    switch (cle)
                    {
                        case "Host": host = valeur; break;
                        case "Database": db = valeur; break;
                        case "Username": user = valeur; break;
                        case "Password": pwdChiffre = valeur; break;
                    }
                }

                if (host == "" || db == "" || user == "")
                    return;

                string pwd = "";
                if (pwdChiffre != "")
                {
                    byte[] octets = ProtectedData.Unprotect(
                        Convert.FromBase64String(pwdChiffre), null, DataProtectionScope.CurrentUser);
                    pwd = Encoding.UTF8.GetString(octets);
                }

                Form1.connectionString = ConstruireChaine(host, db, user, pwd);
            }
            catch (Exception ex)
            {
                // Fichier illisible ou chiffré par un autre utilisateur : on ignore.
                Console.WriteLine("Paramètres non chargés : " + ex.Message);
            }
        }

        // Enregistre la connexion pour les prochains lancements.
        private static void EnregistrerParametres(string host, string db, string user, string pwd)
        {
            try
            {
                Directory.CreateDirectory(DossierConfig);
                string pwdChiffre = Convert.ToBase64String(ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(pwd), null, DataProtectionScope.CurrentUser));
                File.WriteAllLines(FichierConfig, new[]
                {
                    "Host=" + host,
                    "Database=" + db,
                    "Username=" + user,
                    "Password=" + pwdChiffre
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine("Paramètres non enregistrés : " + ex.Message);
            }
        }

        // Vérifie qu'une connexion est configurée avant d'ouvrir un écran.
        private bool ConnexionConfiguree()
        {
            if (!string.IsNullOrWhiteSpace(connectionString))
                return true;

            MessageBox.Show(
                "Configurez d'abord la connexion MySQL dans le menu Paramètres.",
                "Connexion requise",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return false;
        }

        private void paramètresToolStripMenuItem_Click(object sender, EventArgs e)
        {
            // Fenêtre plus compacte
            Form f = new Form
            {
                Text = "Paramètres de connexion",
                Size = new Size(360, 230),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent
            };

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                RowCount = 5,
                ColumnCount = 2,
                Padding = new Padding(10),
                AutoSize = true
            };

            for (int i = 0; i < 5; i++)
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));

            // Champs
            var lblHost = new Label { Text = "Hôte :", Anchor = AnchorStyles.Right, AutoSize = true };
            var txtHost = new TextBox { Anchor = AnchorStyles.Left, Width = 180, Text = "127.0.0.1" };

            var lblDatabase = new Label { Text = "Base de données :", Anchor = AnchorStyles.Right, AutoSize = true };
            var txtDatabase = new TextBox { Anchor = AnchorStyles.Left, Width = 180, Text = "gestion_casiers" };

            var lblUser = new Label { Text = "Utilisateur :", Anchor = AnchorStyles.Right, AutoSize = true };
            var txtUser = new TextBox { Anchor = AnchorStyles.Left, Width = 180, Text = "root" };

            var lblPassword = new Label { Text = "Mot de passe :", Anchor = AnchorStyles.Right, AutoSize = true };
            var txtPassword = new TextBox { Anchor = AnchorStyles.Left, Width = 180, UseSystemPasswordChar = true };

            layout.Controls.Add(lblHost, 0, 0); layout.Controls.Add(txtHost, 1, 0);
            layout.Controls.Add(lblDatabase, 0, 1); layout.Controls.Add(txtDatabase, 1, 1);
            layout.Controls.Add(lblUser, 0, 2); layout.Controls.Add(txtUser, 1, 2);
            layout.Controls.Add(lblPassword, 0, 3); layout.Controls.Add(txtPassword, 1, 3);

            // Bouton plus sobre et plus proche des champs
            var btnSave = new Button
            {
                Text = "Connexion",
                AutoSize = true,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5f),
                Padding = new Padding(10, 3, 10, 3),
                Margin = new Padding(0, 8, 0, 0),
                Anchor = AnchorStyles.None
            };
            btnSave.FlatAppearance.BorderSize = 1;

            var buttonPanel = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                Dock = DockStyle.Fill,
                AutoSize = true,
                Anchor = AnchorStyles.None
            };
            buttonPanel.Controls.Add(btnSave);
            layout.Controls.Add(buttonPanel, 0, 4);
            layout.SetColumnSpan(buttonPanel, 2);

            f.Controls.Add(layout);

            btnSave.Click += (s, ev) =>
            {
                string host = txtHost.Text.Trim();
                string db = txtDatabase.Text.Trim();
                string user = txtUser.Text.Trim();
                string pwd = txtPassword.Text;

                if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(db) || string.IsNullOrEmpty(user))
                {
                    MessageBox.Show("Tous les champs sont obligatoires.");
                    return;
                }

                string connStrTemp = ConstruireChaine(host, db, user, pwd);

                try
                {
                    using (var conn = new MySqlConnection(connStrTemp)) { conn.Open(); }

                    using (var conn = new MySqlConnection(connStrTemp))
                    {
                        conn.Open();
                        new MySqlCommand(
                            @"CREATE TABLE IF NOT EXISTS Configuration (
                        Id INT PRIMARY KEY AUTO_INCREMENT,
                        Host VARCHAR(100),
                        DatabaseName VARCHAR(100),
                        Username VARCHAR(100),
                        Password VARCHAR(100)
                    );", conn).ExecuteNonQuery();

                        new MySqlCommand("TRUNCATE TABLE Configuration;", conn).ExecuteNonQuery();

                        var ins = new MySqlCommand(
                            "INSERT INTO Configuration (Host, DatabaseName, Username, Password) VALUES (@h,@d,@u,@p);", conn);
                        ins.Parameters.AddWithValue("@h", host);
                        ins.Parameters.AddWithValue("@d", db);
                        ins.Parameters.AddWithValue("@u", user);
                        ins.Parameters.AddWithValue("@p", pwd);
                        ins.ExecuteNonQuery();
                    }

                    Form1.connectionString = connStrTemp;
                    EnregistrerParametres(host, db, user, pwd);
                    MessageBox.Show("Paramètres enregistrés et connexion réussie.");
                    f.Close();
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Erreur de connexion : " + ex.Message);
                }
            };

            f.ShowDialog();
        }

        private void personnelsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!ConnexionConfiguree()) return;
            // Formulaire CRUD des personnels
            Form f = new Form
            {
                Text = "Gestion des personnels",
                Size = new Size(800, 600),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent
            };

            // Layout principal
            var mainLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                RowCount = 3,
                ColumnCount = 1,
                Padding = new Padding(20)
            };
            mainLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            mainLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            // Zone de saisie
            var groupBox = new GroupBox
            {
                Text = "Informations du personnel",
                Dock = DockStyle.Top,
                Padding = new Padding(15),
                Height = 160
            };
            var formLayout = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 5,
                Dock = DockStyle.Top,
                AutoSize = true
            };

            var lblNom = new Label { Text = "Nom :", Anchor = AnchorStyles.Right, AutoSize = true };
            var txtNom = new TextBox { Anchor = AnchorStyles.Left, Width = 200 };
            var lblPrenom = new Label { Text = "Prénom :", Anchor = AnchorStyles.Right, AutoSize = true };
            var txtPrenom = new TextBox { Anchor = AnchorStyles.Left, Width = 200 };
            var lblEntreprise = new Label { Text = "Entreprise :", Anchor = AnchorStyles.Right, AutoSize = true };
            var txtEntreprise = new TextBox { Anchor = AnchorStyles.Left, Width = 200 };
            var lblFonction = new Label { Text = "Fonction :", Anchor = AnchorStyles.Right, AutoSize = true };
            var txtFonction = new TextBox { Anchor = AnchorStyles.Left, Width = 200 };
            var chkMateriel = new CheckBox { Text = "Transporte du matériel", Anchor = AnchorStyles.Left, AutoSize = true };

            formLayout.Controls.Add(lblNom, 0, 0); formLayout.Controls.Add(txtNom, 1, 0);
            formLayout.Controls.Add(lblPrenom, 0, 1); formLayout.Controls.Add(txtPrenom, 1, 1);
            formLayout.Controls.Add(lblEntreprise, 0, 2); formLayout.Controls.Add(txtEntreprise, 1, 2);
            formLayout.Controls.Add(lblFonction, 0, 3); formLayout.Controls.Add(txtFonction, 1, 3);
            formLayout.Controls.Add(chkMateriel, 1, 4);

            groupBox.Controls.Add(formLayout);

            // Boutons
            var btnPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, Dock = DockStyle.Top, Height = 40 };
            var btnAjouter = new Button { Text = "➕ Ajouter", AutoSize = true, Padding = new Padding(10, 5, 10, 5) };
            var btnModifier = new Button { Text = "✏️ Modifier", AutoSize = true, Padding = new Padding(10, 5, 10, 5) };
            var btnSuppr = new Button { Text = "🗑️ Supprimer", AutoSize = true, Padding = new Padding(10, 5, 10, 5) };
            btnPanel.Controls.AddRange(new Control[] { btnAjouter, btnModifier, btnSuppr });

            // Grille
            var dg = new DataGridView
            {
                Dock = DockStyle.Fill,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                ReadOnly = true
            };
            var groupBoxDG = new GroupBox
            {
                Text = "Liste des personnels",
                Dock = DockStyle.Fill,
                Padding = new Padding(10)
            };
            groupBoxDG.Controls.Add(dg);

            mainLayout.Controls.Add(groupBox, 0, 0);
            mainLayout.Controls.Add(btnPanel, 0, 1);
            mainLayout.Controls.Add(groupBoxDG, 0, 2);
            f.Controls.Add(mainLayout);

            // Chargement des personnels
            void LoadData()
            {
                var dt = new DataTable();
                using (var conn = new MySqlConnection(connectionString))
                {
                    conn.Open();
                    string sql = @"
            SELECT Id, Nom, Prenom, Entreprise, Fonction, Materiel
              FROM Personnels
             ORDER BY Nom, Prenom";
                    new MySqlDataAdapter(sql, conn).Fill(dt);
                }
                dg.DataSource = dt;
                if (dg.Columns.Contains("Id"))
                    dg.Columns["Id"].Visible = false;
            }

            // Événements Ajouter / Modifier / Supprimer (inchangés)
            btnAjouter.Click += (s, ev) =>
            {
                if (string.IsNullOrWhiteSpace(txtNom.Text) || string.IsNullOrWhiteSpace(txtPrenom.Text))
                {
                    MessageBox.Show("Nom et Prénom obligatoires.");
                    return;
                }
                using (var conn = new MySqlConnection(connectionString))
                {
                    conn.Open();
                    using (var cmd = new MySqlCommand(
                        @"INSERT INTO Personnels
                  (Nom, Prenom, Entreprise, Fonction, Materiel)
                  VALUES (@n,@p,@e,@f,@m)", conn))
                    {
                        cmd.Parameters.AddWithValue("@n", txtNom.Text.Trim());
                        cmd.Parameters.AddWithValue("@p", txtPrenom.Text.Trim());
                        cmd.Parameters.AddWithValue("@e", txtEntreprise.Text.Trim());
                        cmd.Parameters.AddWithValue("@f", txtFonction.Text.Trim());
                        cmd.Parameters.AddWithValue("@m", chkMateriel.Checked ? 1 : 0);
                        cmd.ExecuteNonQuery();
                    }
                }
                LoadData();
            };

            btnModifier.Click += (s, ev) =>
            {
                if (dg.SelectedRows.Count == 0)
                {
                    MessageBox.Show("Sélectionnez un personnel.");
                    return;
                }
                int id = Convert.ToInt32(dg.SelectedRows[0].Cells["Id"].Value);
                using (var conn = new MySqlConnection(connectionString))
                {
                    conn.Open();
                    using (var cmd = new MySqlCommand(
                        @"UPDATE Personnels
                     SET Nom=@n, Prenom=@p, Entreprise=@e, Fonction=@f, Materiel=@m
                   WHERE Id=@id", conn))
                    {
                        cmd.Parameters.AddWithValue("@n", txtNom.Text.Trim());
                        cmd.Parameters.AddWithValue("@p", txtPrenom.Text.Trim());
                        cmd.Parameters.AddWithValue("@e", txtEntreprise.Text.Trim());
                        cmd.Parameters.AddWithValue("@f", txtFonction.Text.Trim());
                        cmd.Parameters.AddWithValue("@m", chkMateriel.Checked ? 1 : 0);
                        cmd.Parameters.AddWithValue("@id", id);
                        cmd.ExecuteNonQuery();
                    }
                }
                LoadData();
            };

            btnSuppr.Click += (s, ev) =>
            {
                if (dg.SelectedRows.Count == 0)
                {
                    MessageBox.Show("Sélectionnez un personnel.");
                    return;
                }
                int id = Convert.ToInt32(dg.SelectedRows[0].Cells["Id"].Value);
                if (MessageBox.Show("Confirmer la suppression ?", "Supprimer", MessageBoxButtons.YesNo)
                    == DialogResult.Yes)
                {
                    using (var conn = new MySqlConnection(connectionString))
                    {
                        conn.Open();
                        using (var cmd = new MySqlCommand(
                            "DELETE FROM Assignations WHERE PersonnelId=@id", conn))
                        {
                            cmd.Parameters.AddWithValue("@id", id);
                            cmd.ExecuteNonQuery();
                        }
                        using (var cmd = new MySqlCommand(
                            "DELETE FROM Personnels WHERE Id=@id", conn))
                        {
                            cmd.Parameters.AddWithValue("@id", id);
                            cmd.ExecuteNonQuery();
                        }
                    }
                    LoadData();
                }
            };

            // Démarrage
            LoadData();
            f.ShowDialog();
        }


        private void casiersToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!ConnexionConfiguree()) return;
            // Formulaire CRUD des casiers
            Form f = new Form
            {
                Text = "Gestion des casiers",
                Size = new Size(800, 600),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent
            };

            var mainLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                RowCount = 3,
                ColumnCount = 1,
                Padding = new Padding(20)
            };
            mainLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            mainLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            // Zone de saisie
            var groupBox = new GroupBox
            {
                Text = "Informations du casier",
                Dock = DockStyle.Top,
                Padding = new Padding(15),
                Height = 120
            };
            var formLayout = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 3,
                Dock = DockStyle.Top,
                AutoSize = true
            };

            var lblNum = new Label { Text = "Numéro :", Anchor = AnchorStyles.Right, AutoSize = true };
            var txtNum = new TextBox { Anchor = AnchorStyles.Left, Width = 200 };
            var lblTaille = new Label { Text = "Taille :", Anchor = AnchorStyles.Right, AutoSize = true };
            var txtTaille = new TextBox { Anchor = AnchorStyles.Left, Width = 200 };
            var lblEmplacement = new Label { Text = "Emplacement :", Anchor = AnchorStyles.Right, AutoSize = true };
            var txtEmplacement = new TextBox { Anchor = AnchorStyles.Left, Width = 200 };

            formLayout.Controls.Add(lblNum, 0, 0); formLayout.Controls.Add(txtNum, 1, 0);
            formLayout.Controls.Add(lblTaille, 0, 1); formLayout.Controls.Add(txtTaille, 1, 1);
            formLayout.Controls.Add(lblEmplacement, 0, 2); formLayout.Controls.Add(txtEmplacement, 1, 2);

            groupBox.Controls.Add(formLayout);

            // Boutons
            var btnPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, Dock = DockStyle.Top, Height = 40 };
            var btnAjouter = new Button { Text = "➕ Ajouter", AutoSize = true, Padding = new Padding(10, 5, 10, 5) };
            var btnModifier = new Button { Text = "✏️ Modifier", AutoSize = true, Padding = new Padding(10, 5, 10, 5) };
            var btnSuppr = new Button { Text = "🗑️ Supprimer", AutoSize = true, Padding = new Padding(10, 5, 10, 5) };
            btnPanel.Controls.AddRange(new Control[] { btnAjouter, btnModifier, btnSuppr });

            // DataGridView
            var dg = new DataGridView
            {
                Dock = DockStyle.Fill,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                ReadOnly = true
            };
            var groupBoxDG = new GroupBox
            {
                Text = "Liste des casiers",
                Dock = DockStyle.Fill,
                Padding = new Padding(10)
            };
            groupBoxDG.Controls.Add(dg);

            mainLayout.Controls.Add(groupBox, 0, 0);
            mainLayout.Controls.Add(btnPanel, 0, 1);
            mainLayout.Controls.Add(groupBoxDG, 0, 2);
            f.Controls.Add(mainLayout);

            // Chargement
            void LoadData()
            {
                using (var conn = new MySqlConnection(connectionString))
                {
                    conn.Open();
                    var da = new MySqlDataAdapter(
                        "SELECT Id, Numero, Taille, Emplacement FROM Casiers ORDER BY Numero",
                        conn
                    );
                    var dt = new DataTable();
                    da.Fill(dt);
                    dg.DataSource = dt;
                    if (dg.Columns.Contains("Id"))
                        dg.Columns["Id"].Visible = false;
                }
            }


            // Ajouter
            btnAjouter.Click += (s, ev) =>
            {
                if (string.IsNullOrWhiteSpace(txtNum.Text))
                {
                    MessageBox.Show("Numéro obligatoire.");
                    return;
                }
                using (var conn = new MySqlConnection(connectionString))
                {
                    conn.Open();
                    using (var cmd = new MySqlCommand(
                        "INSERT INTO Casiers (Numero, Taille, Emplacement) VALUES (@n,@t,@e)",
                        conn
                    ))
                    {
                        cmd.Parameters.AddWithValue("@n", txtNum.Text.Trim());
                        cmd.Parameters.AddWithValue("@t", txtTaille.Text.Trim());
                        cmd.Parameters.AddWithValue("@e", txtEmplacement.Text.Trim());
                        cmd.ExecuteNonQuery();
                    }
                }
                LoadData();
            };

            // Modifier
            btnModifier.Click += (s, ev) =>
            {
                if (dg.SelectedRows.Count == 0) { MessageBox.Show("Sélectionnez un casier."); return; }
                int id = Convert.ToInt32(dg.SelectedRows[0].Cells["Id"].Value);
                using (var conn = new MySqlConnection(connectionString))
                {
                    conn.Open();
                    using (var cmd = new MySqlCommand(
                        "UPDATE Casiers SET Numero=@n,Taille=@t,Emplacement=@e WHERE Id=@id",
                        conn
                    ))
                    {
                        cmd.Parameters.AddWithValue("@n", txtNum.Text.Trim());
                        cmd.Parameters.AddWithValue("@t", txtTaille.Text.Trim());
                        cmd.Parameters.AddWithValue("@e", txtEmplacement.Text.Trim());
                        cmd.Parameters.AddWithValue("@id", id);
                        cmd.ExecuteNonQuery();
                    }
                }
                LoadData();
            };

            // Supprimer
            btnSuppr.Click += (s, ev) =>
            {
                if (dg.SelectedRows.Count == 0) { MessageBox.Show("Sélectionnez un casier."); return; }
                int id = Convert.ToInt32(dg.SelectedRows[0].Cells["Id"].Value);
                if (MessageBox.Show("Confirmer la suppression ?", "Supprimer", MessageBoxButtons.YesNo) == DialogResult.Yes)
                {
                    using (var conn = new MySqlConnection(connectionString))
                    {
                        conn.Open();
                        using (var cmd = new MySqlCommand("DELETE FROM CentraleCasiers WHERE CasierId=@id", conn))
                        {
                            cmd.Parameters.AddWithValue("@id", id);
                            cmd.ExecuteNonQuery();
                        }
                        using (var cmd = new MySqlCommand("DELETE FROM Assignations WHERE CasierId=@id", conn))
                        {
                            cmd.Parameters.AddWithValue("@id", id);
                            cmd.ExecuteNonQuery();
                        }
                        using (var cmd = new MySqlCommand("DELETE FROM Casiers WHERE Id=@id", conn))
                        {
                            cmd.Parameters.AddWithValue("@id", id);
                            cmd.ExecuteNonQuery();
                        }
                    }
                    LoadData();
                }
            };

            LoadData();
            f.ShowDialog();
        }

        private TextBox txtTag;

        private void gestionToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!ConnexionConfiguree()) return;

            Form f = new Form
            {
                Text = "Gestion des centrales",
                Size = new Size(800, 650),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent
            };

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                RowCount = 3,
                ColumnCount = 1,
                Padding = new Padding(20)
            };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            // === Zone de saisie ===
            var groupBox = new GroupBox
            {
                Text = "Informations de la centrale",
                Dock = DockStyle.Top,
                Padding = new Padding(15),
                Height = 260
            };
            var formLayout = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 4,
                Dock = DockStyle.Top,
                AutoSize = true
            };

            var lblIp = new Label { Text = "Adresse IP :", Anchor = AnchorStyles.Right, AutoSize = true };
            var txtIp = new TextBox { Anchor = AnchorStyles.Left, Width = 200 };
            var lblPort = new Label { Text = "Port :", Anchor = AnchorStyles.Right, AutoSize = true };
            var txtPort = new TextBox { Anchor = AnchorStyles.Left, Width = 200 };
            var lblCas = new Label { Text = "Casiers (max 8) :", Anchor = AnchorStyles.Right, AutoSize = true };
            var clbCas = new CheckedListBox
            {
                Anchor = AnchorStyles.Left,
                Width = 200,
                Height = 120,
                CheckOnClick = true
            };

            // Champ + bouton pour lecture tag
            var lblTag = new Label { Text = "Tag RFID :", Anchor = AnchorStyles.Right, AutoSize = true };
            txtTag = new TextBox { Anchor = AnchorStyles.Left, Width = 200 };
            var btnLireTag = new Button { Text = "📶 Lire", AutoSize = true };
            btnLireTag.Visible = false;
            var btnAucunTag = new Button { Text = "❌ Aucun tag", AutoSize = true };
            btnAucunTag.Visible = false;

            // Empêche plus de 8 casiers
            clbCas.ItemCheck += (s, ev) =>
            {
                if (ev.NewValue == CheckState.Checked &&
                    clbCas.CheckedItems.Count >= 8)
                {
                    ev.NewValue = CheckState.Unchecked;
                    MessageBox.Show("Vous ne pouvez pas sélectionner plus de 8 casiers.");
                }
            };

            // Zone RFID
            var tagPanel = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                AutoSize = true,
                Anchor = AnchorStyles.Left
            };
            tagPanel.Controls.AddRange(new Control[] { txtTag, btnLireTag, btnAucunTag });

            formLayout.Controls.Add(lblIp, 0, 0); formLayout.Controls.Add(txtIp, 1, 0);
            formLayout.Controls.Add(lblPort, 0, 1); formLayout.Controls.Add(txtPort, 1, 1);
            formLayout.Controls.Add(lblCas, 0, 2); formLayout.Controls.Add(clbCas, 1, 2);
            formLayout.Controls.Add(lblTag, 0, 3); formLayout.Controls.Add(tagPanel, 1, 3);
            groupBox.Controls.Add(formLayout);

            // === Boutons ===
            var btnPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, Dock = DockStyle.Top, Height = 40 };
            var btnAjouter = new Button { Text = "➕ Ajouter", AutoSize = true, Padding = new Padding(10, 5, 10, 5) };
            var btnSuppr = new Button { Text = "🗑️ Supprimer", AutoSize = true, Padding = new Padding(10, 5, 10, 5) };
            btnPanel.Controls.AddRange(new Control[] { btnAjouter, btnSuppr });

            // === DataGridView ===
            var dg = new DataGridView
            {
                Dock = DockStyle.Fill,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                ReadOnly = true
            };
            var groupBoxDG = new GroupBox
            {
                Text = "Liste des centrales",
                Dock = DockStyle.Fill,
                Padding = new Padding(10)
            };
            groupBoxDG.Controls.Add(dg);

            layout.Controls.Add(groupBox, 0, 0);
            layout.Controls.Add(btnPanel, 0, 1);
            layout.Controls.Add(groupBoxDG, 0, 2);
            f.Controls.Add(layout);

            // ==== Chargement des données ====
            void LoadData()
            {
                var dtCas = new DataTable();
                using (var conn = new MySqlConnection(connectionString))
                {
                    conn.Open();
                    new MySqlDataAdapter("SELECT Id, Numero FROM Casiers ORDER BY Numero", conn).Fill(dtCas);
                }
                clbCas.DataSource = dtCas;
                clbCas.DisplayMember = "Numero";
                clbCas.ValueMember = "Id";

                var dtCent = new DataTable();
                using (var conn = new MySqlConnection(connectionString))
                {
                    conn.Open();
                    string sql = @"
                SELECT c.Id, c.IP, c.Port, c.TagRFID,
                       GROUP_CONCAT(cs.Numero SEPARATOR ', ') AS Casiers
                  FROM Centrales c
             LEFT JOIN CentraleCasiers cc ON c.Id = cc.CentraleId
             LEFT JOIN Casiers cs         ON cc.CasierId = cs.Id
              GROUP BY c.Id, c.IP, c.Port, c.TagRFID
              ORDER BY c.Id";
                    new MySqlDataAdapter(sql, conn).Fill(dtCent);
                }
                dg.DataSource = dtCent;
                if (dg.Columns.Contains("Id")) dg.Columns["Id"].Visible = false;
            }

            // ==== Ajout ====
            btnAjouter.Click += (s, ev) =>
            {
                if (string.IsNullOrWhiteSpace(txtIp.Text) || string.IsNullOrWhiteSpace(txtPort.Text))
                {
                    MessageBox.Show("IP et Port obligatoires.");
                    return;
                }

                if (!int.TryParse(txtPort.Text.Trim(), out int port) || port < 1 || port > 65535)
                {
                    MessageBox.Show("Port invalide (valeur attendue entre 1 et 65535).");
                    return;
                }

                string ip = txtIp.Text.Trim();
                if (!IPAddress.TryParse(ip, out _))
                {
                    MessageBox.Show("Adresse IP invalide.");
                    return;
                }
                string tag = txtTag.Text.Trim();

                using (var conn = new MySqlConnection(connectionString))
                {
                    conn.Open();

                    using (var checkCmd = new MySqlCommand("SELECT COUNT(*) FROM Centrales WHERE IP = @ip", conn))
                    {
                        checkCmd.Parameters.AddWithValue("@ip", ip);
                        long count = (long)checkCmd.ExecuteScalar();
                        if (count > 0)
                        {
                            MessageBox.Show("Une centrale avec cette adresse IP existe déjà.");
                            return;
                        }
                    }

                    int centraleId;
                    using (var cmd = new MySqlCommand(
                        "INSERT INTO Centrales (IP, Port, TagRFID) VALUES (@ip, @p, @tag); SELECT LAST_INSERT_ID();", conn))
                    {
                        cmd.Parameters.AddWithValue("@ip", ip);
                        cmd.Parameters.AddWithValue("@p", port);
                        cmd.Parameters.AddWithValue("@tag", string.IsNullOrWhiteSpace(tag) ? (object)DBNull.Value : tag);
                        centraleId = Convert.ToInt32(cmd.ExecuteScalar());
                    }

                    foreach (DataRowView drv in clbCas.CheckedItems)
                    {
                        int cid = Convert.ToInt32(drv["Id"]);
                        using (var cmd2 = new MySqlCommand(
                            "INSERT INTO CentraleCasiers (CentraleId, CasierId) VALUES (@c, @ci)", conn))
                        {
                            cmd2.Parameters.AddWithValue("@c", centraleId);
                            cmd2.Parameters.AddWithValue("@ci", cid);
                            cmd2.ExecuteNonQuery();
                        }
                    }
                }
                LoadData();
            };

            // ==== Bouton "Aucun tag" ====
            btnAucunTag.Click += (s, ev) => { txtTag.Text = ""; };

            // ==== Bouton "Lire" (simulation RFID) ====
            btnLireTag.Click += (s, ev) =>
            {
                try
                {
                    // Simulation lecture — à remplacer plus tard
                    throw new Exception("Lecteur non connecté");
                }
                catch
                {
                    MessageBox.Show("Aucun lecteur de badge n’est connecté au système principal.");
                }
            };

            // ==== Suppression ====
            btnSuppr.Click += (s, ev) =>
            {
                if (dg.SelectedRows.Count == 0)
                {
                    MessageBox.Show("Sélectionnez une centrale.");
                    return;
                }
                int id = Convert.ToInt32(dg.SelectedRows[0].Cells["Id"].Value);
                if (MessageBox.Show("Confirmer la suppression ?", "Supprimer", MessageBoxButtons.YesNo)
                    == DialogResult.Yes)
                {
                    using (var conn = new MySqlConnection(connectionString))
                    {
                        conn.Open();
                        using (var cmd = new MySqlCommand("DELETE FROM CentraleCasiers WHERE CentraleId=@id", conn))
                        {
                            cmd.Parameters.AddWithValue("@id", id);
                            cmd.ExecuteNonQuery();
                        }
                        using (var cmd = new MySqlCommand("DELETE FROM Centrales WHERE Id=@id", conn))
                        {
                            cmd.Parameters.AddWithValue("@id", id);
                            cmd.ExecuteNonQuery();
                        }
                    }
                    LoadData();
                }
            };

            LoadData();
            f.ShowDialog();
        }

        private void InitRFID()
        {
            try
            {
                foreach (var p in SerialPort.GetPortNames())
                {
                    try
                    {
                        portRFID = new SerialPort(p, 9600) { ReadTimeout = 1000 };
                        portRFID.DataReceived += PortRFID_DataReceived;
                        portRFID.Open();
                        break;
                    }
                    catch
                    {
                        portRFID = null; // Port non utilisable
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Recherche du lecteur RFID impossible : " + ex.Message);
            }

            // Lecteur absent : l'application démarre quand même.
            if (portRFID == null || !portRFID.IsOpen)
                Console.WriteLine("Aucun lecteur RFID détecté.");
        }

        private void PortRFID_DataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            try
            {
                string tag = portRFID.ReadLine().Trim();
                if (IsDisposed) return;
                BeginInvoke(new Action(() =>
                {
                    if (txtTag != null && !txtTag.IsDisposed)
                        txtTag.Text = tag;
                }));
            }
            catch (TimeoutException)
            {
                // Pas de badge complet reçu : on attend le suivant.
            }
            catch (Exception ex)
            {
                Console.WriteLine("Lecture RFID interrompue : " + ex.Message);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            try
            {
                if (portRFID != null && portRFID.IsOpen)
                    portRFID.Close();
            }
            catch { /* fermeture sans conséquence */ }
            base.OnFormClosing(e);
        }

                private void monitoringToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!ConnexionConfiguree()) return;

            Form f = new Form
            {
                Text = "Monitoring des centrales",
                Size = new Size(750, 500),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent
            };

            var mainLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                RowCount = 3,
                ColumnCount = 1,
                Padding = new Padding(20),
                AutoSize = true
            };

            // ===== Bouton Actualiser =====
            var btnRefresh = new Button
            {
                Text = "🔄 Actualiser l'état",
                AutoSize = true,
                Padding = new Padding(10, 5, 10, 5),
                Anchor = AnchorStyles.Left
            };
            var btnPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 40
            };
            btnPanel.Controls.Add(btnRefresh);
            btnRefresh.Location = new Point(0, 5);

            // ===== DataGridView =====
            var dg = new DataGridView
            {
                Dock = DockStyle.Fill,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                RowHeadersVisible = false
            };
            var groupBox = new GroupBox
            {
                Text = "État des centrales",
                Dock = DockStyle.Top,
                Height = 200,
                Padding = new Padding(10)
            };
            groupBox.Controls.Add(dg);

            // ===== Aide de diagnostic =====
            var lblAide = new Label
            {
                Text = "ℹ️ Si une centrale est hors ligne, cela peut être dû à :\n\n" +
                       "- La machine est éteinte\n" +
                       "- Le service réseau est arrêté\n" +
                       "- L'adresse IP est incorrecte\n" +
                       "- Le réseau n'est pas accessible\n" +
                       "- Le pare-feu bloque les pings ICMP",
                AutoSize = true,
                ForeColor = Color.DimGray,
                Padding = new Padding(5)
            };
            var helpBox = new GroupBox
            {
                Text = "Aide au diagnostic",
                Dock = DockStyle.Bottom,
                Height = 120,
                Padding = new Padding(10)
            };
            helpBox.Controls.Add(lblAide);

            // Assemble tout
            mainLayout.Controls.Add(btnPanel, 0, 0);
            mainLayout.Controls.Add(groupBox, 0, 1);
            mainLayout.Controls.Add(helpBox, 0, 2);
            f.Controls.Add(mainLayout);

            // ===== Actualisation =====
            void Actualiser()
            {
                dg.Columns.Clear();
                dg.Rows.Clear();
                dg.Columns.Add("Id", "ID");
                dg.Columns.Add("AdresseIP", "Adresse IP");
                dg.Columns.Add("Port", "Port");
                dg.Columns.Add("Etat", "État");

                using (var conn = new MySqlConnection(connectionString))
                {
                    conn.Open();
                    // On ne joint plus Casiers ici : on ne récupère que les centrales
                    using (var cmd = new MySqlCommand(
                        "SELECT Id, IP, Port FROM Centrales ORDER BY Id", conn))
                    using (var rdr = cmd.ExecuteReader())
                    {
                        while (rdr.Read())
                        {
                            int id = rdr.GetInt32("Id");
                            string ip = rdr.GetString("IP");
                            int port = rdr.GetInt32("Port");
                            bool actif = PingMoniteur(ip);

                            int rowIndex = dg.Rows.Add(
                                id,
                                ip,
                                port,
                                actif ? "🟢 En ligne" : "🔴 Hors ligne"
                            );

                            var cell = dg.Rows[rowIndex].Cells["Etat"];
                            cell.Style.BackColor = actif
                                ? Color.FromArgb(198, 239, 206)
                                : Color.FromArgb(255, 199, 206);
                            cell.Style.ForeColor = Color.Black;
                        }
                    }
                }
            }


            bool PingMoniteur(string ip)
            {
                try
                {
                    using (var ping = new System.Net.NetworkInformation.Ping())
                    {
                        var reply = ping.Send(ip, 1000);
                        return reply.Status == System.Net.NetworkInformation.IPStatus.Success;
                    }
                }
                catch
                {
                    return false;
                }
            }

            btnRefresh.Click += (s, ev) => Actualiser();
            Actualiser();
            f.ShowDialog();
        }

        private void affectationToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!ConnexionConfiguree()) return;
            dataGridView1.Visible = true;
            InitializeAffectationGrid();
            LoadAffectationGrid();
        }

        private void InitializeAffectationGrid()
        {
            // Débranche au cas où, puis rebranche (évite doublons)
            dataGridView1.CurrentCellDirtyStateChanged -= DataGridView1_CurrentCellDirtyStateChanged;
            dataGridView1.CellValueChanged -= DataGridView1_CellValueChanged;

            dataGridView1.Columns.Clear();
            dataGridView1.AllowUserToAddRows = false;
            dataGridView1.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;

            dataGridView1.CurrentCellDirtyStateChanged += DataGridView1_CurrentCellDirtyStateChanged;
            dataGridView1.CellValueChanged += DataGridView1_CellValueChanged;
        }

        private void LoadAffectationGrid()
        {
            // Évite d'écrire en base pendant le chargement de la grille.
            dataGridView1.CellValueChanged -= DataGridView1_CellValueChanged;

            var dtPers = new DataTable();
            using (var conn = new MySqlConnection(connectionString))
            {
                conn.Open();
                new MySqlDataAdapter(@"
            SELECT 
                p.Id AS PersonnelId,
                p.Nom,
                p.Prenom,
                a.CasierId
            FROM Personnels p
            LEFT JOIN Assignations a ON p.Id = a.PersonnelId
            ORDER BY p.Nom, p.Prenom", conn).Fill(dtPers);
            }

            var dtCas = new DataTable();
            using (var conn = new MySqlConnection(connectionString))
            {
                conn.Open();
                new MySqlDataAdapter("SELECT Id, Numero FROM Casiers ORDER BY Numero", conn).Fill(dtCas);
            }

            // Ajoute manuellement l'option "Aucun"
            dtCas.Rows.InsertAt(dtCas.NewRow(), 0);
            dtCas.Rows[0]["Id"] = 0;
            dtCas.Rows[0]["Numero"] = "— Aucun —";

            // Nettoyage
            dataGridView1.Columns.Clear();

            // Affichage du tableau
            dataGridView1.DataSource = dtPers;

            // Cache les colonnes techniques
            if (dataGridView1.Columns.Contains("PersonnelId"))
            dataGridView1.Columns["CasierId"].Visible = false;
            dataGridView1.Columns["PersonnelId"].Visible = false;

            // Ajoute colonne combo liée à CasierId
            var combo = new DataGridViewComboBoxColumn
            {
                DataPropertyName = "CasierId",
                HeaderText = "Casier affecté",
                Name = "Casier",
                DataSource = dtCas,
                DisplayMember = "Numero",
                ValueMember = "Id",
                FlatStyle = FlatStyle.Flat
            };

            dataGridView1.Columns.Add(combo);
            dataGridView1.CellValueChanged += DataGridView1_CellValueChanged;
        }


        // Commit immédiat du choix dans la combo
        private void DataGridView1_CurrentCellDirtyStateChanged(object sender, EventArgs e)
        {
            if (dataGridView1.IsCurrentCellDirty)
                dataGridView1.CommitEdit(DataGridViewDataErrorContexts.Commit);
        }

        // Lorsque l’utilisateur change de casier
        // Lorsque l’utilisateur change le casier dans la grille d’affectation :
        private void DataGridView1_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || dataGridView1.Columns[e.ColumnIndex].Name != "Casier")
                return;

            var row = dataGridView1.Rows[e.RowIndex];
            if (row.Cells["PersonnelId"].Value == null || row.Cells["Casier"].Value == null)
                return;
            int personnelId = Convert.ToInt32(row.Cells["PersonnelId"].Value);
            int newCasierId = Convert.ToInt32(row.Cells["Casier"].Value);

            using (var conn = new MySqlConnection(connectionString))
            {
                conn.Open();

                // Vérifie si le casier est déjà affecté à quelqu’un d’autre
                if (newCasierId != 0)
                {
                    using (var chk = new MySqlCommand(
                        "SELECT PersonnelId FROM Assignations WHERE CasierId = @cid AND PersonnelId <> @pid", conn))
                    {
                        chk.Parameters.AddWithValue("@cid", newCasierId);
                        chk.Parameters.AddWithValue("@pid", personnelId);
                        var conflict = chk.ExecuteScalar();

                        if (conflict != null)
                        {
                            var confirm = MessageBox.Show(
                                "Ce casier est déjà affecté à un autre personnel. Voulez-vous le réaffecter à ce personnel ?",
                                "Casier déjà attribué",
                                MessageBoxButtons.YesNo,
                                MessageBoxIcon.Warning);

                            if (confirm == DialogResult.No)
                            {
                                LoadAffectationGrid(); // recharge pour annuler visuellement
                                return;
                            }

                            // Supprime l'ancienne affectation
                            using (var cmdDel = new MySqlCommand(
                                "DELETE FROM Assignations WHERE CasierId = @cid", conn))
                            {
                                cmdDel.Parameters.AddWithValue("@cid", newCasierId);
                                cmdDel.ExecuteNonQuery();
                            }
                        }
                    }
                }

                // Vérifie si une assignation existe déjà pour cette personne
                int? assignId = null;
                using (var chk = new MySqlCommand(
                    "SELECT Id FROM Assignations WHERE PersonnelId = @pid", conn))
                {
                    chk.Parameters.AddWithValue("@pid", personnelId);
                    var result = chk.ExecuteScalar();
                    if (result != DBNull.Value && result != null)
                        assignId = Convert.ToInt32(result);
                }

                if (assignId.HasValue)
                {
                    if (newCasierId == 0)
                    {
                        // ❌ Suppression
                        using (var cmdDel = new MySqlCommand(
                            "DELETE FROM Assignations WHERE Id = @aid", conn))
                        {
                            cmdDel.Parameters.AddWithValue("@aid", assignId.Value);
                            cmdDel.ExecuteNonQuery();
                        }
                    }
                    else
                    {
                        // ✏️ Mise à jour
                        using (var cmdUpd = new MySqlCommand(
                            "UPDATE Assignations SET CasierId = @cid WHERE Id = @aid", conn))
                        {
                            cmdUpd.Parameters.AddWithValue("@cid", newCasierId);
                            cmdUpd.Parameters.AddWithValue("@aid", assignId.Value);
                            cmdUpd.ExecuteNonQuery();
                        }
                    }
                }
                else if (newCasierId != 0)
                {
                    // ➕ Nouvelle assignation
                    using (var cmdIns = new MySqlCommand(
                        "INSERT INTO Assignations (PersonnelId, CasierId, Objets, Etat) VALUES (@pid,@cid,0,0)", conn))
                    {
                        cmdIns.Parameters.AddWithValue("@pid", personnelId);
                        cmdIns.Parameters.AddWithValue("@cid", newCasierId);
                        cmdIns.ExecuteNonQuery();
                    }
                }
            }

            // MAJ du modèle pour que l'affichage reste cohérent
            if (row.DataBoundItem is DataRowView drv)
                drv.Row["CasierId"] = newCasierId;
        }

        private void visualisationToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!ConnexionConfiguree()) return;
            // Création de la fenêtre
            Form f = new Form
            {
                Text = "Visualisation des affectations",
                Size = new Size(900, 500),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent
            };

            var dg = new DataGridView
            {
                Dock = DockStyle.Fill,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                RowHeadersVisible = false
            };

            f.Controls.Add(dg);

            // Récupération des données croisées
            var dt = new DataTable();
            using (var conn = new MySqlConnection(connectionString))
            {
                conn.Open();
                var sql = @"
            SELECT DISTINCT
                p.Nom,
                p.Prenom,
                p.Entreprise,
                p.Fonction,
                cs.Numero AS Casier,
                c.TagRFID AS RFID,
                '' AS Statut,
                '' AS Vide 
            FROM Personnels p
            LEFT JOIN Assignations a     ON p.Id = a.PersonnelId
            LEFT JOIN Casiers cs         ON a.CasierId = cs.Id
            LEFT JOIN CentraleCasiers cc ON cs.Id = cc.CasierId
            LEFT JOIN Centrales c        ON cc.CentraleId = c.Id
            ORDER BY p.Nom, p.Prenom";

                new MySqlDataAdapter(sql, conn).Fill(dt);
            }

            // Il est attendu dans statut : ouvert/fermé 
            // Il est attendu dans Vide : Casier vide ou Présence d'un objet
            dg.DataSource = dt;

            f.ShowDialog();
        }

        private void testerPort81ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            TesterEtatPort81();
        }

        private void TesterEtatPort81()
        {
            string arduinoIP = "192.168.1.111"; // Adresse IP de l'Arduino
            int port = 81;

            try
            {
                using (TcpClient client = new TcpClient())
                {
                    client.Connect(IPAddress.Parse(arduinoIP), port);

                    using (NetworkStream stream = client.GetStream())
                    using (StreamWriter writer = new StreamWriter(stream))
                    {
                        writer.AutoFlush = true;
                        writer.WriteLine("2");  // Envoie "2" à l'Arduino
                    }

                    MessageBox.Show("✅ Port 81 en ligne et '2' envoyé à l'Arduino.");
                }
            }
            catch (SocketException)
            {
                MessageBox.Show("❌ Le port 81 est inaccessible (carte déconnectée ou bloquée).");
            }
            catch (Exception ex)
            {
                MessageBox.Show("❌ Erreur : " + ex.Message);
            }
        }

    }
}
