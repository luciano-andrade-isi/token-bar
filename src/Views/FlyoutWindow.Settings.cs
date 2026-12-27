using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using TokenBar.Controls;
using TokenBar.Providers;
using TokenBar.Services;

namespace TokenBar.Views;

/// <summary>Modo "Configurar": o painel troca as colunas dos provedores por um formulário do settings.json.</summary>
public partial class FlyoutWindow
{
    private bool _editing;
    private bool _returnFromExternalFile;
    /// <summary>Cópia editada; só vai para o arquivo em "Salvar".</summary>
    private AppSettings? _draft;
    private StackPanel? _providerList;
    private TextBox? _refreshBox, _offsetBox, _opacityBox;
    private TextBlock? _formError;
    private string? _originalDevice;
    private string? _deviceName;
    private CancellationTokenSource? _updateRequest;

    private void BeginEdit()
    {
        // Mantém a largura atual do painel para a janela não "pular" ao trocar de modo.
        double width = Math.Max(2 * ColumnWidth, Sections.ActualWidth);
        _draft = _app.Settings.Clone();
        try { _originalDevice = ClaudeDeviceName.Read(); }
        catch (Exception) { _originalDevice = null; }
        _deviceName = _originalDevice;
        _editing = true;
        Sections.Children.Clear();
        Sections.Children.Add(BuildSettingsForm(width));
        Build();
        Place();
    }

    private void EndEdit()
    {
        _updateRequest?.Cancel();
        _editing = false;
        _draft = null;
        _providerList = null;
        Build();
        Place();
    }

    private async Task SaveEdit()
    {
        var d = _draft;
        if (d == null) return;
        if (!int.TryParse(_refreshBox!.Text.Trim(), out var refresh) || refresh is < 1 or > 120)
        {
            ShowFormError("Intervalo de atualização: use um número de 1 a 120.");
            return;
        }
        if (!TryDouble(_offsetBox!.Text, out var offset) || offset < 0)
        {
            ShowFormError("Distância: use um número maior ou igual a 0.");
            return;
        }
        if (!int.TryParse(_opacityBox!.Text.Trim(), out var opacity) || opacity is < 0 or > 100)
        {
            ShowFormError("Opacidade: use um número de 0 a 100.");
            return;
        }
        d.RefreshMinutes = refresh;
        d.Offset = offset;
        d.FlyoutOpacity = opacity;
        foreach (var p in d.Providers)
        {
            p.Command = Blank(p.Command);
            p.File = Blank(p.File);
            p.Cookie = Blank(p.Cookie);
            p.Model = Blank(p.Model);
            if (p.Id == "claude" && p.NewRelic is { } nr && (nr.AccountId <= 0 || nr.ProtectedUserKey == null))
            {
                ShowFormError("New Relic: informe o Account ID e a User key.");
                return;
            }
        }
        var name = _deviceName?.Trim();
        bool rename = name != _originalDevice && name != null;
        if (rename && !ClaudeDeviceName.IsValid(name!))
        {
            ShowFormError("Nome do PC: use de 1 a 24 letras, números, hífens ou sublinhados. Reserve Nuvem para as tarefas cloud.");
            return;
        }
        if (!d.Save())
        {
            ShowFormError("Não foi possível gravar o settings.json (veja o log).");
            return;
        }
        if (rename)
        {
            try { ClaudeDeviceName.Save(_originalDevice!, name!); }
            catch (InvalidOperationException ex)
            {
                ShowFormError(ex.Message);
                return;
            }
            catch (Exception)
            {
                ShowFormError("Não foi possível salvar o nome do PC. Confira o arquivo de configuração do Claude.");
                return;
            }
        }
        EndEdit();
        await _app.ReloadSettings();
    }

    private void ShowFormError(string text)
    {
        if (_formError == null) return;
        _formError.Text = text;
        _formError.Visibility = Visibility.Visible;
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static bool TryDouble(string text, out double v) =>
        double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    private UIElement BuildSettingsForm(double width)
    {
        var d = _draft!;
        var grid = new Grid { Width = width };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        // Geral
        var general = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
        general.Children.Add(Heading("Configurações"));
        general.Children.Add(new TextBlock
        {
            Text = AppSettings.FilePath, FontSize = 11.5, Foreground = Res("FgTertiary"),
            TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = AppSettings.FilePath, Margin = new Thickness(0, 0, 0, 4),
        });

        _refreshBox = Field(d.RefreshMinutes.ToString(CultureInfo.InvariantCulture), 64);
        general.Children.Add(Setting("Atualizar a cada (min)", "De 1 a 120. Abrir o painel também atualiza.", _refreshBox));

        var anchors = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var (value, label) in new[] { ("Tray", "Bandeja"), ("Left", "Esquerda"), ("Right", "Direita") })
        {
            var rb = new RadioButton
            {
                Content = label, GroupName = "anchor", Style = (Style)FindResource("Segment"),
                IsChecked = string.Equals(d.Anchor, value, StringComparison.OrdinalIgnoreCase),
            };
            rb.Checked += (_, _) => d.Anchor = value;
            anchors.Children.Add(rb);
        }
        general.Children.Add(Setting("Posição do widget medida a partir de", "Bandeja acompanha ícones que aparecem e somem.", anchors, below: true));

        _offsetBox = Field(d.Offset.ToString("0.##", CultureInfo.InvariantCulture), 64);
        general.Children.Add(Setting("Distância (px)", "Muda sozinha quando você arrasta o widget.", _offsetBox));
        general.Children.Add(Setting("Procurar espaço livre na barra", "Na próxima abertura (depois desliga).",
            Switch(d.AutoPlace, v => d.AutoPlace = v)));
        _opacityBox = Field(d.FlyoutOpacity.ToString(CultureInfo.InvariantCulture), 64);
        general.Children.Add(Setting("Opacidade do painel (%)", "De 0 a 100. Só com transparência do Windows ligada.", _opacityBox));
        general.Children.Add(Setting("Integrar com o notify do Codex", "Mostra quando o Codex termina ou pede aprovação.",
            Switch(d.CodexNotify, v => d.CodexNotify = v)));
        general.Children.Add(UpdateControls());

        _formError = new TextBlock
        {
            FontSize = 12.5, Foreground = Res("Warning"), TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed,
        };
        general.Children.Add(_formError);
        grid.Children.Add(general);

        // Provedores
        var providers = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
        providers.Children.Add(Heading("Provedores"));
        providers.Children.Add(new TextBlock
        {
            Text = "A ordem aqui é a ordem na barra e no painel.", FontSize = 11.5, Foreground = Res("FgTertiary"),
            Margin = new Thickness(0, 0, 0, 4),
        });
        _providerList = new StackPanel();
        providers.Children.Add(_providerList);
        FillProviders();
        grid.Children.Add(Cell(new Border
        {
            Child = providers, BorderBrush = Res("Divider"), BorderThickness = new Thickness(1, 0, 0, 0),
        }, 1));
        return grid;
    }

    private UIElement UpdateControls()
    {
        var status = new TextBlock
        {
            Text = $"Versão {ReleaseUpdate.Current}", FontSize = 11.5, Foreground = Res("FgSecondary"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0),
        };
        var button = new Button
        {
            Content = "Verificar atualizações", Style = (Style)FindResource("LinkButton"),
            Foreground = Res("Fg"), Focusable = true, HorizontalAlignment = HorizontalAlignment.Left,
        };
        var panel = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        panel.Children.Add(new Border
        {
            Child = button, BorderBrush = Res("Track"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5), HorizontalAlignment = HorizontalAlignment.Left,
        });
        panel.Children.Add(status);
        ReleaseUpdate? update = null;
        button.Click += async (_, _) =>
        {
            if (update != null && HasPendingChanges())
            {
                status.Text = "Salve ou cancele suas alterações antes de atualizar.";
                Place();
                return;
            }
            using var request = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            _updateRequest = request;
            button.IsEnabled = false;
            status.Text = update == null ? "Consultando o GitHub…" : "Baixando e verificando o pacote…";
            try
            {
                if (update == null)
                {
                    update = await ReleaseUpdate.CheckAsync(request.Token);
                    status.Text = update == null ? $"Versão {ReleaseUpdate.Current} atualizada."
                        : $"Versão {ReleaseUpdate.Current} instalada. O TokenBar será reiniciado após a atualização.";
                }
                else
                {
                    Sections.IsEnabled = SaveButton.IsEnabled = false;
                    await _app.InstallUpdateAsync(update, request.Token);
                }
            }
            catch (Exception ex)
            {
                Log.Write("Atualização: " + ex.GetType().Name);
                status.Text = ex switch
                {
                    InvalidDataException or InvalidOperationException => ex.Message,
                    UnauthorizedAccessException => "Sem permissão para gravar na pasta do TokenBar.",
                    OperationCanceledException => "Verificação ou download interrompido.",
                    _ => "Não foi possível atualizar. Confira a conexão e tente novamente.",
                };
                update = null;
            }
            finally
            {
                _updateRequest = null;
                Sections.IsEnabled = SaveButton.IsEnabled = button.IsEnabled = true;
                button.Content = update == null ? "Verificar atualizações" : $"Atualizar para v{update.Version}";
                Place();
            }
        };
        return panel;
    }

    private bool HasPendingChanges() =>
        _draft == null || !_draft.Matches(_app.Settings) || _deviceName != _originalDevice ||
        _refreshBox!.Text.Trim() != _draft.RefreshMinutes.ToString(CultureInfo.InvariantCulture) ||
        _opacityBox!.Text.Trim() != _draft.FlyoutOpacity.ToString(CultureInfo.InvariantCulture) ||
        _offsetBox!.Text.Trim() != _draft.Offset.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Refeita ao reordenar; os valores ficam no rascunho, então nada se perde.</summary>
    private void FillProviders()
    {
        var d = _draft!;
        var list = _providerList!;
        list.Children.Clear();
        for (int i = 0; i < d.Providers.Count; i++)
        {
            var p = d.Providers[i];
            int index = i;
            var card = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };

            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(new ProviderIcon
            {
                ProviderId = p.Id, Width = 18, Height = 18, Foreground = Res("Fg"),
                Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
            });
            head.Children.Add(Cell(new TextBlock
            {
                Text = ProviderVisuals.Name(p.Id), FontSize = 14, FontWeight = FontWeights.SemiBold,
                Foreground = Res("Fg"), VerticalAlignment = VerticalAlignment.Center,
            }, 1));
            var arrows = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            arrows.Children.Add(Arrow("", "Subir", index > 0, () => Move(index, -1)));
            arrows.Children.Add(Arrow("", "Descer", index < d.Providers.Count - 1, () => Move(index, 1)));
            head.Children.Add(Cell(arrows, 2));
            head.Children.Add(Cell(Switch(p.Enabled, v => p.Enabled = v), 3));

            card.Children.Add(head);
            list.Children.Add(card);
            if (p.Id == "claude") card.Children.Add(NewRelicFields(p));
            // Provedores com fonte nativa só ligam/desligam; Grok (e ids desconhecidos) dependem de comando/arquivo.
            if (p.Id is "claude" or "codex" or "antigravity" or "copilot") continue;

            var fields = new StackPanel { Margin = new Thickness(28, 2, 0, 0) };
            fields.Children.Add(TextSetting("Comando", "Imprime JSON no formato do TokenBar.", p.Command, v => p.Command = v));
            fields.Children.Add(TextSetting("Arquivo", "JSON no formato do TokenBar.", p.File, v => p.File = v));
            if (p.Id == "grok")
            {
                var cookie = new PasswordBox { Style = (Style)FindResource("SecretField"), Password = p.Cookie ?? "" };
                cookie.PasswordChanged += (_, _) => p.Cookie = cookie.Password;
                fields.Children.Add(Labeled("Cookie do grok.com (experimental)", cookie));
                fields.Children.Add(TextSetting("Modelo consultado", null, p.Model, v => p.Model = v));
            }
            card.Children.Add(fields);
        }
    }

    private UIElement NewRelicFields(ProviderSettings provider)
    {
        var fields = new StackPanel { Margin = new Thickness(28, 0, 0, 0) };
        var config = provider.NewRelic ?? new NewRelicSettings();
        var inputs = new StackPanel { Visibility = provider.NewRelic == null ? Visibility.Collapsed : Visibility.Visible };
        var result = new TextBlock
        {
            FontSize = 12, Foreground = Res("FgSecondary"), TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed,
        };
        var guide = new Button
        {
            Content = "Abrir guia", Style = (Style)FindResource("LinkButton"), Foreground = Res("Fg"),
            ToolTip = "Abrir o passo a passo no navegador", Focusable = true,
        };
        var test = new Button
        {
            Content = "Testar conexão e envio", Style = (Style)FindResource("LinkButton"), Focusable = true,
            Foreground = Res("Fg"),
            ToolTip = "Consulta a conta e envia uma métrica de teste deste PC, fora do consumo do Claude.",
            Visibility = inputs.Visibility,
        };
        var claudeSettings = new Button
        {
            Content = "Abrir settings.json do Claude", Style = (Style)FindResource("LinkButton"),
            Foreground = Res("Fg"), Focusable = true,
            ToolTip = $"Editar tokenbar.device em OTEL_RESOURCE_ATTRIBUTES\n{ClaudeProvider.SettingsPath}",
        };
        CancellationTokenSource? check = null;
        void ResetCheck()
        {
            check?.Cancel();
            check = null;
            test.IsEnabled = true;
            test.Content = "Testar conexão e envio";
            result.Visibility = Visibility.Collapsed;
        }
        void ShowResult(string message)
        {
            result.Text = message;
            result.Visibility = Visibility.Visible;
            Place();
        }
        void OpenExternalFile(ProcessStartInfo start, string error)
        {
            try
            {
                _returnFromExternalFile = true;
                using var process = Process.Start(start);
                if (IsVisible) HideFlyout();
            }
            catch (Exception)
            {
                _returnFromExternalFile = false;
                ShowResult(error);
            }
        }
        guide.Click += (_, _) =>
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Guia-TokenBar-New-Relic.html");
            if (!File.Exists(path))
            {
                ShowResult("Coloque Guia-TokenBar-New-Relic.html na pasta do TokenBar.exe.");
                return;
            }
            OpenExternalFile(new ProcessStartInfo(path) { UseShellExecute = true },
                "Não foi possível abrir o guia. Confira o navegador padrão do Windows.");
        };
        claudeSettings.Click += (_, _) =>
        {
            var path = ClaudeProvider.SettingsPath;
            if (!File.Exists(path))
            {
                ShowResult($"O Claude ainda não tem um arquivo de configuração em {path}.");
                return;
            }
            var editor = new ProcessStartInfo("notepad.exe") { UseShellExecute = false };
            editor.ArgumentList.Add(path);
            OpenExternalFile(editor, "Não foi possível abrir o settings.json do Claude no Bloco de Notas.");
        };
        test.Click += async (_, _) =>
        {
            if (config.AccountId <= 0 || config.ProtectedUserKey == null)
            {
                ShowResult("Informe o Account ID e a User key para testar.");
                return;
            }
            using var current = new CancellationTokenSource();
            check = current;
            test.IsEnabled = false;
            test.Content = "Testando…";
            ShowResult("Consultando a conta no New Relic…");
            var progress = new Progress<string>(message =>
            {
                if (!current.IsCancellationRequested) ShowResult(message);
            });
            try
            {
                await NewRelicDiagnostics.CheckAsync(config, progress, current.Token);
            }
            catch (OperationCanceledException) when (current.IsCancellationRequested) { }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized ||
                                                  ex.StatusCode == System.Net.HttpStatusCode.Forbidden)
            {
                ShowResult("Consulta recusada. Confira a User key e a região.");
            }
            catch (Exception)
            {
                ShowResult("Falha na consulta. Confira o Account ID, a User key, a região e a conexão.");
            }
            finally
            {
                if (check == current)
                {
                    check = null;
                    test.IsEnabled = true;
                    test.Content = "Testar conexão e envio";
                }
            }
        };
        fields.Unloaded += (_, _) => ResetCheck();
        fields.Children.Add(Setting("Histórico pelo New Relic", null, Switch(provider.NewRelic != null, enabled =>
        {
            ResetCheck();
            provider.NewRelic = enabled ? config : null;
            inputs.Visibility = test.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            Place();
        })));
        var account = Field(config.AccountId > 0 ? config.AccountId.ToString() : "", double.NaN);
        account.TextChanged += (_, _) =>
        {
            ResetCheck();
            config.AccountId = int.TryParse(account.Text, out int id) ? id : 0;
        };
        inputs.Children.Add(Labeled("Account ID", account));
        var key = new PasswordBox { Style = (Style)FindResource("SecretField") };
        try { key.Password = config.ReadUserKey(); }
        catch (Exception) { config.ProtectedUserKey = null; }
        key.PasswordChanged += (_, _) =>
        {
            ResetCheck();
            config.SetUserKey(key.Password);
        };
        inputs.Children.Add(Labeled("User key de consulta", key));
        inputs.Children.Add(Setting("Região Europa", "Desligado para EUA", Switch(config.Europe, v =>
        {
            ResetCheck();
            config.Europe = v;
        })));
        var device = Field(_deviceName ?? "", double.NaN);
        device.IsEnabled = _originalDevice != null && File.Exists(ClaudeProvider.SettingsPath);
        device.TextChanged += (_, _) => _deviceName = device.Text;
        inputs.Children.Add(Labeled("Nome do PC", device));
        inputs.Children.Add(new TextBlock
        {
            Text = device.IsEnabled ? "O novo nome vale a partir da próxima sessão do Claude."
                : "Confira o settings.json do Claude para editar o nome.",
            Foreground = Res("FgTertiary"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0),
        });
        fields.Children.Add(inputs);
        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var button in new[] { guide, test, claudeSettings })
        {
            var frame = new Border
            {
                Child = button, BorderBrush = Res("Track"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 6, 3),
            };
            frame.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(Visibility)) { Source = button });
            actions.Children.Add(frame);
        }
        fields.Children.Add(actions);
        fields.Children.Add(result);
        return fields;
    }

    private void Move(int index, int delta)
    {
        var list = _draft!.Providers;
        int target = index + delta;
        if (target < 0 || target >= list.Count) return;
        (list[index], list[target]) = (list[target], list[index]);
        FillProviders();
    }

    private TextBlock Heading(string text) => new()
    {
        Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Res("Fg"),
    };

    /// <summary>Rótulo + dica à esquerda e o controle à direita (ou abaixo, com <paramref name="below"/>).</summary>
    private UIElement Setting(string label, string? hint, UIElement control, bool below = false)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = label, FontSize = 13.5, Foreground = Res("Fg"), TextWrapping = TextWrapping.Wrap });
        if (hint != null)
            text.Children.Add(new TextBlock { Text = hint, FontSize = 11.5, Foreground = Res("FgTertiary"), TextWrapping = TextWrapping.Wrap });
        if (below)
        {
            var stack = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            stack.Children.Add(text);
            stack.Children.Add(control);
            return stack;
        }
        var row = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(text);
        if (control is FrameworkElement fe) { fe.VerticalAlignment = VerticalAlignment.Center; fe.Margin = new Thickness(12, 0, 0, 0); }
        row.Children.Add(Cell(control, 1));
        return row;
    }

    private UIElement TextSetting(string label, string? hint, string? value, Action<string> set)
    {
        var box = Field(value ?? "", double.NaN);
        box.TextChanged += (_, _) => set(box.Text);
        if (hint != null) box.ToolTip = hint;
        return Labeled(label, box);
    }

    private UIElement Labeled(string label, Control field)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = Res("FgSecondary"), Margin = new Thickness(0, 0, 0, 3) });
        stack.Children.Add(field);
        return stack;
    }

    private TextBox Field(string text, double width) => new()
    {
        Text = text, Width = width, Style = (Style)FindResource("Field"),
    };

    private ToggleButton Switch(bool on, Action<bool> set)
    {
        var t = new ToggleButton { IsChecked = on, Style = (Style)FindResource("Switch") };
        t.Checked += (_, _) => set(true);
        t.Unchecked += (_, _) => set(false);
        return t;
    }

    private Button Arrow(string glyph, string tip, bool enabled, Action click)
    {
        var b = new Button
        {
            Content = glyph, FontFamily = ProviderVisuals.IconFont, FontSize = 11, ToolTip = tip,
            Style = (Style)FindResource("LinkButton"), IsEnabled = enabled,
        };
        b.Click += (_, _) => click();
        return b;
    }
}
