using System.Text;

namespace Transcript;

public partial class MainForm : Form
{
    private static readonly Color StatusNormalColor = Color.FromArgb(165, 175, 190);
    private static readonly Color StatusThinkingColor = Color.FromArgb(245, 200, 95);

    private readonly AppSettings _settings;
    private bool _loadingUi = true;
    private volatile bool _isProcessing;

    private readonly ComboBox _cboLang = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        FlatStyle = FlatStyle.Flat,
        DrawMode = DrawMode.OwnerDrawFixed,
        BackColor = Color.FromArgb(40, 44, 52),
        ForeColor = Color.WhiteSmoke,
        Width = 155,
        Margin = new Padding(0, 1, 6, 0)
    };
    private readonly TextBox _txtPrompt = new()
    {
        PlaceholderText = "Ex: .NET, C#, SQL, AWS, Docker",
        BackColor = Color.FromArgb(40, 44, 52),
        ForeColor = Color.WhiteSmoke,
        BorderStyle = BorderStyle.FixedSingle,
        Dock = DockStyle.Fill
    };
    private readonly Button _btnToggle = CreateAutoButton("Iniciar", Color.FromArgb(34, 139, 87), new Padding(12, 3, 12, 3));
    private readonly Button _btnForce = CreateAutoButton("Transcrever agora", Color.FromArgb(48, 108, 175), new Padding(10, 3, 10, 3));
    private readonly Button _btnClear = CreateAutoButton("Limpar", Color.FromArgb(62, 68, 81), new Padding(10, 3, 10, 3));
    private readonly Button _btnSave = CreateAutoButton("Salvar TXT", Color.FromArgb(62, 68, 81), new Padding(10, 3, 10, 3));
    private readonly Button _btnSettings = CreateAutoButton("Configurações", Color.FromArgb(52, 58, 70), new Padding(8, 2, 8, 2));
    private readonly Button _btnDiag = CreateAutoButton("Diagnóstico", Color.FromArgb(52, 58, 70), new Padding(8, 2, 8, 2));
    private readonly Button _btnLogs = CreateAutoButton("Logs", Color.FromArgb(52, 58, 70), new Padding(8, 2, 8, 2));
    private readonly CheckBox _chkTopMost = new()
    {
        Text = "Sempre no topo",
        AutoSize = true,
        ForeColor = Color.Gainsboro,
        Margin = new Padding(4, 6, 8, 0)
    };
    private readonly TrackBar _trkOpacity = new()
    {
        Minimum = 60,
        Maximum = 100,
        Width = 90,
        Height = 26,
        AutoSize = false,
        TickStyle = TickStyle.None,
        Margin = new Padding(2, 3, 0, 0)
    };
    private readonly ProgressBar _vuMeter = new()
    {
        Minimum = 0,
        Maximum = 100,
        Height = 6,
        Dock = DockStyle.Fill,
        Margin = new Padding(0, 5, 0, 0)
    };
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
        ForeColor = StatusNormalColor,
        AutoEllipsis = true,
        Margin = new Padding(0, 0, 8, 0),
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
        _settings = AppSettings.Load();

        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Legenda ao Vivo — 100% Local";
        Width = 980;
        Height = 350;
        MinimumSize = new Size(760, 250);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(30, 33, 40);
        ForeColor = Color.Gainsboro;
        Font = new Font("Segoe UI", 9.5f);

        BuildLayout();
        ApplySettingsToUi();
        WireEvents();
        _loadingUi = false;
    }

    private static Button CreateAutoButton(string text, Color back, Padding padding)
    {
        var btn = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = padding,
            FlatStyle = FlatStyle.Flat,
            BackColor = back,
            ForeColor = Color.White,
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false,
            Margin = new Padding(0, 0, 6, 0)
        };
        btn.FlatAppearance.BorderSize = 0;
        return btn;
    }

    private void BuildLayout()
    {
        _cboLang.Items.AddRange(["Auto (PT/EN)", "Português (PT-BR)", "Inglês (EN)"]);
        _cboLang.ItemHeight = Font.Height + 6;
        _cboLang.DrawItem += DrawDarkComboItem;

        _btnForce.Enabled = false;
        _btnForce.BackColor = Color.FromArgb(46, 56, 70);
        _btnSettings.Margin = new Padding(0, 0, 6, 0);
        _btnDiag.Margin = new Padding(0, 0, 6, 0);
        _btnLogs.Margin = new Padding(0);

        var topPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8, 8, 8, 6),
            BackColor = Color.FromArgb(30, 33, 40),
            WrapContents = true
        };
        topPanel.Controls.Add(_btnToggle);
        topPanel.Controls.Add(_btnForce);
        topPanel.Controls.Add(_cboLang);
        topPanel.Controls.Add(_btnClear);
        topPanel.Controls.Add(_btnSave);
        topPanel.Controls.Add(_chkTopMost);
        topPanel.Controls.Add(new Label
        {
            Text = "Opacidade:",
            AutoSize = true,
            Margin = new Padding(2, 6, 2, 0),
            ForeColor = Color.Gainsboro
        });
        topPanel.Controls.Add(_trkOpacity);

        var promptPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(10, 0, 10, 8),
            BackColor = Color.FromArgb(30, 33, 40)
        };
        promptPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        promptPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        promptPanel.Controls.Add(new Label
        {
            Text = "Prompt:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 8, 0),
            ForeColor = Color.FromArgb(180, 190, 205)
        }, 0, 0);
        promptPanel.Controls.Add(_txtPrompt, 1, 0);

        var captionContainer = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12, 8, 12, 8),
            BackColor = Color.FromArgb(20, 22, 26)
        };
        captionContainer.Controls.Add(_rtbCaptions);

        var statusRightButtons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0),
            BackColor = Color.FromArgb(26, 29, 35)
        };
        statusRightButtons.Controls.Add(_btnSettings);
        statusRightButtons.Controls.Add(_btnDiag);
        statusRightButtons.Controls.Add(_btnLogs);

        var statusPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 2,
            Padding = new Padding(10, 6, 10, 4),
            BackColor = Color.FromArgb(26, 29, 35)
        };
        statusPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        statusPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        statusPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        statusPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        statusPanel.Controls.Add(_lblStatus, 0, 0);
        statusPanel.Controls.Add(statusRightButtons, 1, 0);
        statusPanel.Controls.Add(_vuMeter, 0, 1);
        statusPanel.SetColumnSpan(_vuMeter, 2);

        Controls.Add(captionContainer);
        Controls.Add(promptPanel);
        Controls.Add(topPanel);
        Controls.Add(statusPanel);
    }

    private static void DrawDarkComboItem(object? sender, DrawItemEventArgs e)
    {
        if (sender is not ComboBox combo || e.Index < 0) return;

        bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
        Color bgColor = selected ? Color.FromArgb(62, 68, 81) : Color.FromArgb(40, 44, 52);

        using var bg = new SolidBrush(bgColor);
        e.Graphics.FillRectangle(bg, e.Bounds);

        string text = combo.Items[e.Index]?.ToString() ?? string.Empty;
        TextRenderer.DrawText(
            e.Graphics,
            text,
            combo.Font,
            Rectangle.Inflate(e.Bounds, -4, 0),
            Color.WhiteSmoke,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);

        e.DrawFocusRectangle();
    }

    private void ApplySettingsToUi()
    {
        TopMost = _settings.TopMost;
        _chkTopMost.Checked = _settings.TopMost;
        _trkOpacity.Value = Math.Clamp(_settings.OpacityPercent, 60, 100);
        Opacity = _trkOpacity.Value / 100.0;
        _txtPrompt.Text = _settings.VocabularyPrompt;

        _cboLang.SelectedIndex = _settings.LastLanguageMode switch
        {
            LanguageMode.Portuguese => 1,
            LanguageMode.English => 2,
            _ => 0
        };
    }

    private void WireEvents()
    {
        Shown += (_, _) => RunStartupCheck();
        _btnToggle.Click += async (_, _) => await ToggleAsync();
        _btnForce.Click += (_, _) => ForceTranscribeNow();
        _btnClear.Click += (_, _) =>
        {
            _rtbCaptions.Clear();
            _history.Clear();
            AppLogger.Info("UI", "Histórico de legendas limpo pelo usuário.");
        };
        _btnSave.Click += (_, _) => SaveHistory();
        _btnSettings.Click += (_, _) => OpenSettings();
        _btnDiag.Click += (_, _) => ShowDiagnosticsDialog();
        _btnLogs.Click += (_, _) => OpenLogs();

        _cboLang.SelectedIndexChanged += (_, _) =>
        {
            if (_loadingUi) return;
            _settings.LastLanguageMode = SelectedLanguage;
            _settings.Save();
            ShowSelectedModelStatus();
        };
        _chkTopMost.CheckedChanged += (_, _) =>
        {
            TopMost = _chkTopMost.Checked;
            if (!_loadingUi)
            {
                _settings.TopMost = _chkTopMost.Checked;
                _settings.Save();
            }
        };
        _trkOpacity.Scroll += (_, _) =>
        {
            Opacity = _trkOpacity.Value / 100.0;
            if (!_loadingUi)
                _settings.OpacityPercent = _trkOpacity.Value;
        };
        _txtPrompt.TextChanged += (_, _) =>
        {
            if (!_loadingUi)
                _settings.VocabularyPrompt = _txtPrompt.Text;
        };

        FormClosing += OnFormClosing;
    }

    private void ForceTranscribeNow()
    {
        if (!_isRunning || _chunker is null) return;

        bool sent = _chunker.FlushNow();
        if (sent)
        {
            string msg = _isProcessing
                ? "⏳ Pensando... (trecho atual enviado para a fila)"
                : "⏳ Pensando... (transcrição solicitada manualmente)";
            SetStatus(msg, StatusThinkingColor);
        }
        else if (!_isProcessing)
        {
            SetStatus("Nada acumulado ainda — ouvindo...", StatusNormalColor);
        }
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_closeAfterStop) return;

        _settings.Save();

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

    private LanguageMode SelectedLanguage => _cboLang.SelectedIndex switch
    {
        1 => LanguageMode.Portuguese,
        2 => LanguageMode.English,
        _ => LanguageMode.AutoPtEn
    };

    private void RunStartupCheck()
    {
        var report = EnvironmentChecker.RunChecks(SelectedLanguage, _settings);

        if (report.HasErrors)
            SetStatus("Há pendências no ambiente. Abra Configurações ou Diagnóstico.");
        else if (report.HasWarnings)
            SetStatus("Pronto (com avisos). Clique em Diagnóstico para detalhes.");
        else
            ShowSelectedModelStatus();
    }

    private void ShowSelectedModelStatus()
    {
        string? file = _settings.GetModelFile(SelectedLanguage);
        SetStatus(string.IsNullOrWhiteSpace(file)
            ? "Nenhum modelo configurado para este idioma. Clique em Configurações."
            : $"Pronto | Modelo: {file} | Threads: {_settings.GetEffectiveThreads()} | Corte: {_settings.MaxChunkSeconds:F1}s");
    }

    private void OpenSettings()
    {
        using var dlg = new SettingsForm(_settings);
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            RunStartupCheck();
        }
    }

    private void ShowDiagnosticsDialog()
    {
        Cursor = Cursors.WaitCursor;
        try
        {
            var report = EnvironmentChecker.RunChecks(SelectedLanguage, _settings);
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
            ShowSelectedModelStatus();
            return;
        }

        var langMode = SelectedLanguage;
        string? modelFile = _settings.GetModelFile(langMode);
        string prompt = _txtPrompt.Text;

        _settings.VocabularyPrompt = prompt;
        _settings.LastLanguageMode = langMode;
        _settings.Save();

        var preflight = EnvironmentChecker.RunChecks(langMode, _settings);
        if (preflight.HasErrors)
        {
            MessageBox.Show(
                this,
                $"Foram encontrados problemas que impedem iniciar:\n\n{preflight.ToFormattedText()}\n\nVeja também: {AppLogger.CurrentLogFile}",
                "Verificação de recursos",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            SetStatus("Falha na verificação de recursos. Abra Configurações ou Diagnóstico.");
            return;
        }

        SetControlsEnabled(false);
        _btnToggle.Enabled = false;
        _cts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<string>(msg => SetStatus(msg));

            _transcriber = await Task.Run(
                () => TranscriptionService.CreateAsync(
                    langMode,
                    modelFile!,
                    _settings.GetEffectiveThreads(),
                    prompt,
                    progress,
                    _cts.Token),
                _cts.Token);

            _chunker = new AudioChunker(maxChunkSeconds: _settings.MaxChunkSeconds);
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
            _btnForce.Enabled = true;
            _btnForce.BackColor = Color.FromArgb(48, 108, 175);
            SetStatus($"Ouvindo ({modelFile})...");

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
                double audioSec = samples.Length / (double)AudioChunker.TargetSampleRate;
                _isProcessing = true;
                SetStatus($"⏳ Pensando... ({audioSec:F1}s de áudio)", StatusThinkingColor);

                TranscriptionResult? result;
                try
                {
                    result = await transcriber.TranscribeAsync(samples, ct);
                }
                finally
                {
                    _isProcessing = false;
                }

                if (IsDisposed) continue;

                if (result is null)
                {
                    SetStatus($"Ouvindo... (sem fala detectada em {audioSec:F1}s)", StatusNormalColor);
                    continue;
                }

                double rtf = result.ElapsedMs / (result.AudioSeconds * 1000.0);
                string line = $"[{DateTime.Now:HH:mm:ss} | {result.Language}] {result.Text}";
                _history.AppendLine(line);

                try
                {
                    BeginInvoke(() =>
                    {
                        AppendCaption(result.Language, result.Text);
                        _lblStatus.ForeColor = StatusNormalColor;
                        _lblStatus.Text = $"{result.Language} | {result.AudioSeconds:F1}s → {result.ElapsedMs}ms (RTF {rtf:F2}x)";
                    });
                }
                catch { /* janela fechando */ }
            }
        }
        catch (OperationCanceledException)
        {
            AppLogger.Info("Worker", "Loop de transcrição cancelado.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Worker", "Erro no loop de transcrição.", ex);
            SetStatus($"Erro na transcrição (veja Logs): {ex.Message}");
        }
        finally
        {
            _isProcessing = false;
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
                _btnForce.Enabled = false;
                _btnForce.BackColor = Color.FromArgb(46, 56, 70);
                SetStatus("Aguardando transcrição em andamento finalizar...", StatusThinkingColor);
            }

            _cts?.Cancel();

            _chunker?.Dispose();
            _chunker = null;

            if (_workerTask is not null)
            {
                try { await _workerTask; } catch { /* já logado */ }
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
                _btnForce.Enabled = false;
                _btnForce.BackColor = Color.FromArgb(46, 56, 70);
                SetControlsEnabled(true);
            }
        }
    }

    private void SetControlsEnabled(bool enabled)
    {
        _cboLang.Enabled = enabled;
        _txtPrompt.Enabled = enabled;
        _btnSettings.Enabled = enabled;
    }

    private void SetStatus(string text, Color? color = null)
    {
        if (!IsDisposed && IsHandleCreated)
        {
            try
            {
                BeginInvoke(() =>
                {
                    _lblStatus.ForeColor = color ?? StatusNormalColor;
                    _lblStatus.Text = text;
                });
            }
            catch { /* janela fechando */ }
        }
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