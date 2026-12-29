using System.Text;

namespace Transcript;

public partial class MainForm : Form
{
    private readonly ComboBox _cboModel = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 175 };
    private readonly ComboBox _cboLang = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    private readonly TextBox _txtPrompt = new() { PlaceholderText = "Termos da vaga (ex: .NET, C#, SQL, AWS, Docker)" };
    private readonly Button _btnToggle = new() { Text = "Iniciar", Width = 85, Height = 30 };
    private readonly Button _btnClear = new() { Text = "Limpar", Width = 70, Height = 30 };
    private readonly Button _btnSave = new() { Text = "Salvar TXT", Width = 85, Height = 30 };
    private readonly Button _btnDiag = new() { Text = "Diagnóstico", Width = 92, Height = 24, Dock = DockStyle.Right };
    private readonly Button _btnLogs = new() { Text = "Logs", Width = 62, Height = 24, Dock = DockStyle.Right };
    private readonly CheckBox _chkTopMost = new() { Text = "Sempre no topo", Checked = true, AutoSize = true, ForeColor = Color.Gainsboro };
    private readonly TrackBar _trkOpacity = new() { Minimum = 60, Maximum = 100, Value = 95, Width = 80, TickStyle = TickStyle.None };
    private readonly ProgressBar _vuMeter = new() { Minimum = 0, Maximum = 100, Height = 6, Dock = DockStyle.Bottom };
    private readonly RichTextBox _rtbCaptions = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        BorderStyle = BorderStyle.None,
        BackColor = Color.FromArgb(20, 22, 26),
        ForeColor = Color.FromArgb(245, 247, 250),
        Font = new Font("Segoe UI", 14.5f, FontStyle.Regular),
        ScrollBars = RichTextBoxScrollBars.Vertical
    };
    private readonly Label _lblStatus = new()
    {
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Color.FromArgb(165, 175, 190),
        Text = "Pronto."
    };

    private AudioChunker? _chunker;
    private TranscriptionService? _transcriber;
    private CancellationTokenSource? _cts;
    private Task? _workerTask;
    private readonly StringBuilder _history = new();
    private bool _isRunning;
    private bool _isStopping;
    private bool _closeAfterStop;

    public MainForm()
    {
        Text = "Legenda ao Vivo — 100% Local";
        Width = 940;
        Height = 330;
        MinimumSize = new Size(700, 230);
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        Opacity = 0.95;
        BackColor = Color.FromArgb(30, 33, 40);
        ForeColor = Color.Gainsboro;
        Font = new Font("Segoe UI", 9.5f);

        BuildLayout();
        WireEvents();
    }

    private void BuildLayout()
    {
        _cboModel.Items.AddRange(["small (recomendado)", "base (mais rápido)", "large-v3-turbo (Q5_0)"]);
        _cboModel.SelectedIndex = 0;

        _cboLang.Items.AddRange(["Auto (PT/EN)", "Português", "Inglês"]);
        _cboLang.SelectedIndex = 0;

        StyleButton(_btnToggle, Color.FromArgb(34, 139, 87));
        StyleButton(_btnClear, Color.FromArgb(62, 68, 81));
        StyleButton(_btnSave, Color.FromArgb(62, 68, 81));
        StyleButton(_btnDiag, Color.FromArgb(52, 58, 70));
        StyleButton(_btnLogs, Color.FromArgb(52, 58, 70));

        _txtPrompt.BackColor = Color.FromArgb(40, 44, 52);
        _txtPrompt.ForeColor = Color.WhiteSmoke;
        _txtPrompt.BorderStyle = BorderStyle.FixedSingle;

        var topPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 44,
            Padding = new Padding(8, 7, 8, 4),
            BackColor = Color.FromArgb(30, 33, 40),
            WrapContents = false
        };
        topPanel.Controls.Add(_btnToggle);
        topPanel.Controls.Add(_cboModel);
        topPanel.Controls.Add(_cboLang);
        topPanel.Controls.Add(_btnClear);
        topPanel.Controls.Add(_btnSave);
        topPanel.Controls.Add(_chkTopMost);
        topPanel.Controls.Add(new Label { Text = "Opacidade:", AutoSize = true, Padding = new Padding(8, 6, 0, 0), ForeColor = Color.Gainsboro });
        topPanel.Controls.Add(_trkOpacity);

        var promptPanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = 32,
            Padding = new Padding(10, 2, 10, 6),
            BackColor = Color.FromArgb(30, 33, 40)
        };
        _txtPrompt.Dock = DockStyle.Fill;
        promptPanel.Controls.Add(_txtPrompt);

        var captionContainer = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12, 8, 12, 8),
            BackColor = Color.FromArgb(20, 22, 26)
        };
        captionContainer.Controls.Add(_rtbCaptions);

        var statusRightButtons = new Panel
        {
            Dock = DockStyle.Right,
            Width = 162,
            Padding = new Padding(0, 3, 0, 3),
            BackColor = Color.FromArgb(26, 29, 35)
        };
        var spacer = new Panel { Dock = DockStyle.Right, Width = 6 };
        statusRightButtons.Controls.Add(_btnLogs);
        statusRightButtons.Controls.Add(spacer);
        statusRightButtons.Controls.Add(_btnDiag);

        var statusPanel = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 36,
            Padding = new Padding(10, 0, 10, 2),
            BackColor = Color.FromArgb(26, 29, 35)
        };
        statusPanel.Controls.Add(_lblStatus);
        statusPanel.Controls.Add(statusRightButtons);
        statusPanel.Controls.Add(_vuMeter);

        Controls.Add(captionContainer);
        Controls.Add(promptPanel);
        Controls.Add(topPanel);
        Controls.Add(statusPanel);
    }

    private static void StyleButton(Button btn, Color back)
    {
        btn.FlatStyle = FlatStyle.Flat;
        btn.FlatAppearance.BorderSize = 0;
        btn.BackColor = back;
        btn.ForeColor = Color.White;
        btn.Cursor = Cursors.Hand;
        btn.Margin = new Padding(0, 0, 6, 0);
    }

    private void WireEvents()
    {
        Shown += (_, _) => RunStartupCheck();
        _btnToggle.Click += async (_, _) => await ToggleAsync();
        _btnClear.Click += (_, _) =>
        {
            _rtbCaptions.Clear();
            _history.Clear();
            AppLogger.Info("UI", "Histórico de legendas limpo pelo usuário.");
        };
        _btnSave.Click += (_, _) => SaveHistory();
        _btnDiag.Click += (_, _) => ShowDiagnosticsDialog();
        _btnLogs.Click += (_, _) => OpenLogs();
        _chkTopMost.CheckedChanged += (_, _) => TopMost = _chkTopMost.Checked;
        _trkOpacity.Scroll += (_, _) => Opacity = _trkOpacity.Value / 100.0;
        FormClosing += OnFormClosing;
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_closeAfterStop) return;

        if (_isRunning || _isStopping || _workerTask is not null)
        {
            e.Cancel = true;
            if (!_isStopping)
            {
                BeginInvoke(async () =>
                {
                    await StopCaptureAsync();
                    _closeAfterStop = true;
                    Close();
                });
            }
        }
    }

    private ModelOption SelectedModel => _cboModel.SelectedIndex switch
    {
        1 => ModelOption.Base,
        2 => ModelOption.LargeV3TurboQ5,
        _ => ModelOption.Small
    };

    private LanguageMode SelectedLanguage => _cboLang.SelectedIndex switch
    {
        1 => LanguageMode.Portuguese,
        2 => LanguageMode.English,
        _ => LanguageMode.AutoPtEn
    };

    private void RunStartupCheck()
    {
        var report = EnvironmentChecker.RunChecks(SelectedModel, checkNetworkIfModelMissing: false);

        if (report.HasErrors)
            SetStatus("Atenção: há erros no ambiente. Clique em Diagnóstico.");
        else if (report.HasWarnings)
            SetStatus("Pronto (com avisos). Clique em Diagnóstico para ver detalhes.");
        else
            SetStatus("Ambiente OK! Clique em Iniciar.");
    }

    private void ShowDiagnosticsDialog()
    {
        Cursor = Cursors.WaitCursor;
        try
        {
            var report = EnvironmentChecker.RunChecks(SelectedModel, checkNetworkIfModelMissing: true);
            var icon = report.HasErrors ? MessageBoxIcon.Error
                : report.HasWarnings ? MessageBoxIcon.Warning
                : MessageBoxIcon.Information;

            MessageBox.Show(
                this,
                $"{report.ToFormattedText()}\n\nArquivo de log:\n{AppLogger.CurrentLogFile}",
                "Diagnóstico do Ambiente",
                MessageBoxButtons.OK,
                icon);
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    private void OpenLogs()
    {
        try
        {
            AppLogger.OpenCurrentLogOrFolder();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Não foi possível abrir os logs: {ex.Message}", "Logs", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task ToggleAsync()
    {
        if (_isStopping) return;

        if (_isRunning)
        {
            AppLogger.Info("UI", "Parada solicitada pelo usuário.");
            await StopCaptureAsync();
            SetStatus("Parado.");
            return;
        }

        var modelOption = SelectedModel;
        var langMode = SelectedLanguage;
        string prompt = _txtPrompt.Text;

        var preflight = EnvironmentChecker.RunChecks(modelOption, checkNetworkIfModelMissing: false);
        if (preflight.HasErrors)
        {
            MessageBox.Show(
                this,
                $"Foram encontrados problemas que impedem iniciar:\n\n{preflight.ToFormattedText()}\n\nVeja também: {AppLogger.CurrentLogFile}",
                "Verificação de recursos",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            SetStatus("Falha na verificação de recursos. Clique em Diagnóstico.");
            return;
        }

        SetControlsEnabled(false);
        _btnToggle.Enabled = false;
        _cts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<string>(SetStatus);

            _transcriber = await Task.Run(
                () => TranscriptionService.CreateAsync(modelOption, langMode, prompt, progress, _cts.Token),
                _cts.Token);

            _chunker = new AudioChunker();
            _chunker.LevelChanged += level =>
            {
                if (!IsDisposed && IsHandleCreated)
                {
                    try { BeginInvoke(() => _vuMeter.Value = (int)(level * 100)); }
                    catch { /* janela fechando */ }
                }
            };
            _chunker.Start();

            _isRunning = true;
            _btnToggle.Text = "Parar";
            _btnToggle.BackColor = Color.FromArgb(185, 58, 58);
            _btnToggle.Enabled = true;
            SetStatus("Ouvindo o áudio do computador...");

            _workerTask = Task.Run(() => RunTranscriptionLoopAsync(_chunker, _transcriber, _cts.Token));
        }
        catch (OperationCanceledException)
        {
            await StopCaptureAsync();
            SetStatus("Cancelado.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("UI", "Erro ao iniciar captura/transcrição.", ex);
            await StopCaptureAsync();
            MessageBox.Show(
                this,
                $"{ex.Message}\n\nDetalhes salvos em:\n{AppLogger.CurrentLogFile}",
                "Erro ao iniciar",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            SetStatus($"Erro: {ex.Message}");
        }
    }

    private async Task RunTranscriptionLoopAsync(AudioChunker chunker, TranscriptionService transcriber, CancellationToken ct)
    {
        AppLogger.Info("Worker", "Loop de transcrição iniciado.");
        try
        {
            await foreach (var samples in chunker.Reader.ReadAllAsync(ct))
            {
                var result = await transcriber.TranscribeAsync(samples, ct);
                if (result is null || IsDisposed) continue;

                double rtf = result.ElapsedMs / (result.AudioSeconds * 1000.0);
                string line = $"[{DateTime.Now:HH:mm:ss} | {result.Language}] {result.Text}";
                _history.AppendLine(line);

                BeginInvoke(() =>
                {
                    AppendCaption(result.Language, result.Text);
                    _lblStatus.Text = $"{result.Language} | {result.AudioSeconds:F1}s de áudio → {result.ElapsedMs}ms na CPU (RTF {rtf:F2}x)";
                });
            }
        }
        catch (OperationCanceledException)
        {
            AppLogger.Info("Worker", "Loop de transcrição cancelado.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Worker", "Erro no loop de transcrição.", ex);
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => _lblStatus.Text = $"Erro na transcrição (veja Logs): {ex.Message}");
        }
        finally
        {
            AppLogger.Info("Worker", "Loop de transcrição encerrado.");
        }
    }

    private void AppendCaption(string lang, string text)
    {
        if (_rtbCaptions.TextLength > 0)
            _rtbCaptions.AppendText(Environment.NewLine);

        _rtbCaptions.SelectionStart = _rtbCaptions.TextLength;
        _rtbCaptions.SelectionColor = lang == "PT"
            ? Color.FromArgb(110, 210, 155)
            : Color.FromArgb(115, 185, 255);
        _rtbCaptions.SelectionFont = new Font("Segoe UI", 10f, FontStyle.Bold);
        _rtbCaptions.AppendText($"[{lang}] ");

        _rtbCaptions.SelectionStart = _rtbCaptions.TextLength;
        _rtbCaptions.SelectionColor = Color.FromArgb(245, 247, 250);
        _rtbCaptions.SelectionFont = new Font("Segoe UI", 14.5f, FontStyle.Regular);
        _rtbCaptions.AppendText(text);

        _rtbCaptions.ScrollToCaret();
    }

    private async Task StopCaptureAsync()
    {
        if (_isStopping) return;
        _isStopping = true;
        _isRunning = false;

        try
        {
            if (!IsDisposed && IsHandleCreated)
            {
                _btnToggle.Enabled = false;
                _btnToggle.Text = "Parando...";
                SetStatus("Aguardando transcrição em andamento finalizar...");
            }

            _cts?.Cancel();

            _chunker?.Dispose();
            _chunker = null;

            // Aguarda o worker terminar ANTES de liberar a memória nativa do Whisper!
            if (_workerTask is not null)
            {
                try { await _workerTask; } catch { /* já logado no worker */ }
                _workerTask = null;
            }

            if (_transcriber is not null)
            {
                var transcriberToDispose = _transcriber;
                _transcriber = null;
                await Task.Run(transcriberToDispose.Dispose);
            }

            _cts?.Dispose();
            _cts = null;
        }
        finally
        {
            _isStopping = false;

            if (!IsDisposed && IsHandleCreated)
            {
                _vuMeter.Value = 0;
                _btnToggle.Text = "Iniciar";
                _btnToggle.BackColor = Color.FromArgb(34, 139, 87);
                _btnToggle.Enabled = true;
                SetControlsEnabled(true);
            }
        }
    }

    private void SetControlsEnabled(bool enabled)
    {
        _cboModel.Enabled = enabled;
        _cboLang.Enabled = enabled;
        _txtPrompt.Enabled = enabled;
    }

    private void SetStatus(string text)
    {
        if (!IsDisposed && IsHandleCreated)
            BeginInvoke(() => _lblStatus.Text = text);
    }

    private void SaveHistory()
    {
        if (_history.Length == 0) return;

        using var dlg = new SaveFileDialog
        {
            Filter = "Texto (*.txt)|*.txt",
            FileName = $"transcricao-{DateTime.Now:yyyy-MM-dd-HHmm}.txt"
        };

        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            File.WriteAllText(dlg.FileName, _history.ToString(), Encoding.UTF8);
            AppLogger.Info("UI", $"Transcrição exportada para: {dlg.FileName}");
        }
    }
}