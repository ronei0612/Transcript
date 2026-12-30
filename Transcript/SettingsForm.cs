using System.Diagnostics;

namespace Transcript;

public sealed class SettingsForm : Form
{
    private readonly AppSettings _settings;

    private readonly ComboBox _cboAuto = CreateModelCombo();
    private readonly ComboBox _cboPt = CreateModelCombo();
    private readonly ComboBox _cboEn = CreateModelCombo();
    private readonly ComboBox _cboThreads = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    private readonly NumericUpDown _numMaxChunk = new()
    {
        DecimalPlaces = 1,
        Increment = 0.5m,
        Minimum = 2.0m,
        Maximum = 15.0m,
        Width = 90,
        BackColor = Color.FromArgb(40, 44, 52),
        ForeColor = Color.WhiteSmoke
    };
    private readonly Label _lblWarning = new()
    {
        AutoSize = false,
        Dock = DockStyle.Fill,
        ForeColor = Color.FromArgb(245, 190, 90),
        TextAlign = ContentAlignment.MiddleLeft
    };

    public SettingsForm(AppSettings settings)
    {
        _settings = settings;

        Text = "Configurações";
        Width = 540;
        Height = 365;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(30, 33, 40);
        ForeColor = Color.Gainsboro;
        Font = new Font("Segoe UI", 9.5f);

        BuildLayout();
        LoadValues();
    }

    private static ComboBox CreateModelCombo() => new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        Dock = DockStyle.Fill,
        BackColor = Color.FromArgb(40, 44, 52),
        ForeColor = Color.WhiteSmoke
    };

    private void BuildLayout()
    {
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16, 14, 16, 10),
            ColumnCount = 2,
            RowCount = 7
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        AddRow(table, 0, "Auto (PT/EN):", _cboAuto);
        AddRow(table, 1, "Português (PT-BR):", _cboPt);
        AddRow(table, 2, "Inglês (EN):", _cboEn);

        var hint = new Label
        {
            Text = $"Pasta lida: {EnvironmentChecker.ModelsDirectory}",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(140, 150, 168),
            Font = new Font("Segoe UI", 8.2f),
            AutoEllipsis = true
        };
        table.Controls.Add(hint, 0, 3);
        table.SetColumnSpan(hint, 2);

        _cboThreads.BackColor = Color.FromArgb(40, 44, 52);
        _cboThreads.ForeColor = Color.WhiteSmoke;
        AddRow(table, 4, "Threads da CPU:", _cboThreads);

        var chunkPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0) };
        chunkPanel.Controls.Add(_numMaxChunk);
        chunkPanel.Controls.Add(new Label
        {
            Text = "segundos (menor = legenda aparece mais cedo)",
            AutoSize = true,
            Padding = new Padding(6, 5, 0, 0),
            ForeColor = Color.FromArgb(160, 170, 185),
            Font = new Font("Segoe UI", 8.5f)
        });
        AddRow(table, 5, "Corte máximo:", chunkPanel);

        table.Controls.Add(_lblWarning, 0, 6);
        table.SetColumnSpan(_lblWarning, 2);

        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 50,
            Padding = new Padding(14, 9, 14, 9),
            BackColor = Color.FromArgb(26, 29, 35)
        };

        var btnOpenFolder = CreateButton("Abrir pasta models", Color.FromArgb(52, 58, 70), 130);
        btnOpenFolder.Dock = DockStyle.Left;
        btnOpenFolder.Click += (_, _) => OpenModelsFolder();

        var btnReload = CreateButton("Recarregar", Color.FromArgb(52, 58, 70), 90);
        btnReload.Dock = DockStyle.Left;
        btnReload.Click += (_, _) => PopulateModels(keepSelection: true);

        var btnSave = CreateButton("Salvar", Color.FromArgb(34, 139, 87), 85);
        btnSave.Dock = DockStyle.Right;
        btnSave.Click += (_, _) => SaveAndClose();

        var btnCancel = CreateButton("Cancelar", Color.FromArgb(62, 68, 81), 85);
        btnCancel.Dock = DockStyle.Right;
        btnCancel.DialogResult = DialogResult.Cancel;

        footer.Controls.Add(btnReload);
        footer.Controls.Add(new Panel { Dock = DockStyle.Left, Width = 8 });
        footer.Controls.Add(btnOpenFolder);
        footer.Controls.Add(btnCancel);
        footer.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 8 });
        footer.Controls.Add(btnSave);

        Controls.Add(table);
        Controls.Add(footer);

        AcceptButton = btnSave;
        CancelButton = btnCancel;

        _cboAuto.SelectedIndexChanged += (_, _) => UpdateWarning();
        _cboPt.SelectedIndexChanged += (_, _) => UpdateWarning();
        _cboEn.SelectedIndexChanged += (_, _) => UpdateWarning();
    }

    private static void AddRow(TableLayoutPanel table, int row, string labelText, Control control)
    {
        var lbl = new Label
        {
            Text = labelText,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.Gainsboro
        };
        table.Controls.Add(lbl, 0, row);
        table.Controls.Add(control, 1, row);
    }

    private static Button CreateButton(string text, Color back, int width)
    {
        var btn = new Button
        {
            Text = text,
            Width = width,
            FlatStyle = FlatStyle.Flat,
            BackColor = back,
            ForeColor = Color.White,
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderSize = 0;
        return btn;
    }

    private void LoadValues()
    {
        PopulateModels(keepSelection: false);

        int autoThreads = Math.Max(2, Environment.ProcessorCount - 2);
        _cboThreads.Items.Add($"Auto ({autoThreads} de {Environment.ProcessorCount})");
        for (int i = 1; i <= Environment.ProcessorCount; i++)
            _cboThreads.Items.Add($"{i} {(i == 1 ? "thread" : "threads")}");

        _cboThreads.SelectedIndex = Math.Clamp(_settings.CpuThreads, 0, Environment.ProcessorCount);
        _numMaxChunk.Value = (decimal)Math.Clamp(_settings.MaxChunkSeconds, 2.0, 15.0);

        UpdateWarning();
    }

    private void PopulateModels(bool keepSelection)
    {
        string? curAuto = keepSelection ? _cboAuto.SelectedItem as string : _settings.AutoModelFile;
        string? curPt = keepSelection ? _cboPt.SelectedItem as string : _settings.PtModelFile;
        string? curEn = keepSelection ? _cboEn.SelectedItem as string : _settings.EnModelFile;

        var models = AppSettings.ListAvailableModels().ToArray();

        FillCombo(_cboAuto, models, curAuto);
        FillCombo(_cboPt, models, curPt);
        FillCombo(_cboEn, models, curEn);

        UpdateWarning();
    }

    private static void FillCombo(ComboBox combo, string[] models, string? preferred)
    {
        combo.Items.Clear();
        if (models.Length == 0)
            return;

        combo.Items.AddRange(models);

        if (!string.IsNullOrWhiteSpace(preferred))
        {
            int idx = Array.FindIndex(models, m => m.Equals(preferred, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                combo.SelectedIndex = idx;
                return;
            }
        }

        combo.SelectedIndex = 0;
    }

    private void UpdateWarning()
    {
        if (_cboAuto.Items.Count == 0)
        {
            _lblWarning.Text = "Nenhum arquivo .bin encontrado na pasta models. Baixe um modelo e clique em Recarregar.";
            return;
        }

        var warnings = new List<string>();
        if (AppSettings.IsEnglishOnlyModel(_cboAuto.SelectedItem as string))
            warnings.Add("Auto está usando um modelo .en (só inglês).");
        if (AppSettings.IsEnglishOnlyModel(_cboPt.SelectedItem as string))
            warnings.Add("PT-BR está usando um modelo .en (só inglês).");

        _lblWarning.Text = warnings.Count > 0 ? "Atenção: " + string.Join(" ", warnings) : string.Empty;
    }

    private void OpenModelsFolder()
    {
        try
        {
            Directory.CreateDirectory(EnvironmentChecker.ModelsDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = EnvironmentChecker.ModelsDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Não foi possível abrir a pasta: {ex.Message}", "Erro", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void SaveAndClose()
    {
        _settings.AutoModelFile = _cboAuto.SelectedItem as string;
        _settings.PtModelFile = _cboPt.SelectedItem as string;
        _settings.EnModelFile = _cboEn.SelectedItem as string;
        _settings.CpuThreads = Math.Max(0, _cboThreads.SelectedIndex);
        _settings.MaxChunkSeconds = (double)_numMaxChunk.Value;
        _settings.Save();

        DialogResult = DialogResult.OK;
        Close();
    }
}