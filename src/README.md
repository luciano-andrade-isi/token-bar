# TokenBar

Widget para a barra de tarefas do Windows 11 que mostra o uso dos agentes de código
(Claude, Codex, Grok, Antigravity e GitHub Copilot). Na barra aparecem só os provedores com dados: ícone + % da
janela de 5 horas (ou da semanal, marcada com um `s` sobrescrito). Um clique abre o painel com
todos os provedores: 5h, semana, horários de reset e resets grátis com a validade do próximo.

## Estrutura

```
D:\Programs\TokenBar\
  TokenBar.exe      app (precisa do .NET 8 Desktop Runtime)
  settings.json     configurações (criado na primeira execução)
  src\              código-fonte (este README)
```

## Compilar

Dentro de `src\`:

```bash
dotnet publish -c Release -o .. -r win-x64 --self-contained false -p:PublishSingleFile=true
```

Feche o TokenBar antes (botão direito → Sair). Para testar sem login: `TokenBar.exe --demo`;
`--open` abre o painel ao iniciar.

## Uso

- **Clique**: abre/fecha o painel. **Arrastar** na horizontal: move o widget na barra.
- **Botão direito** (no widget ou no ícone da bandeja): atualizar, editar/recarregar configurações,
  reposicionar automaticamente, sair.
- **Configurar** (rodapé do painel): edita o `settings.json` no próprio painel. **Salvar** grava o
  arquivo e recarrega; **Cancelar** (ou Esc) descarta.
- Na primeira execução ele procura um espaço livre à esquerda da bandeja, desviando de outros
  widgets (FluentFlyout etc.).
- Some sozinho com app em tela cheia ou com a barra auto-ocultada.

## De onde vêm os dados

| Provedor    | Fonte |
|-------------|-------|
| Claude      | Token do Claude Code em `~/.claude/.credentials.json` → `api.anthropic.com/api/oauth/usage?cedar_ember=1` (inclui os resets grátis; o servidor só os devolve para o User-Agent do Claude Code CLI). Token vencido é renovado com o `refreshToken` (mesmo fluxo do CLI) e gravado de volta no arquivo, então não é preciso abrir o Claude Code. |
| Codex       | Login em `~/.codex/auth.json` → `chatgpt.com/backend-api/wham/usage` e `/wham/rate-limit-reset-credits` (resets grátis e validade). |
| Antigravity | Language server local do Antigravity (token CSRF da linha de comando → `GetUserStatus`). Só com o Antigravity aberto. |
| Grok        | Não há API local. Use `command`/`file` (abaixo) ou, experimental, `cookie` do grok.com. |
| Copilot     | Login do app GitHub Copilot (o mesmo do CLI) no Gerenciador de Credenciais (`copilot-cli/https://github.com:<usuário>`) → `api.github.com/copilot_internal/user` (cota mensal de premium requests). |

### Consumo do mês

O gráfico vai do dia 1 até hoje. Passe o mouse sobre uma barra para consultar o dia.
O total do mês e as barras diárias somam leitura (entrada nova, em azul) e
escrita (saída, em verde), sem cache. A tabela mostra as duas parcelas e o
cache total de cada modelo. Um traço na tabela indica um valor indisponível.
No Codex, o gráfico e a tabela usam os registros deste PC. O `codex app-server`
informa o total diário da conta sem a divisão entre leitura, escrita e cache.
O cabeçalho do dia mostra a leitura (entrada nova) à esquerda e a escrita (saída)
à direita, ambas sem cache. No Codex, esses valores vêm dos registros deste PC.
Ao lado da data, **≈ R$** indica o custo estimado dos modelos, incluindo cache.
O TokenBar usa o custo em USD informado pelo Claude no New Relic ou calcula uma
estimativa com as tarifas padrão dos modelos reconhecidos nos logs locais.
No Codex, a estimativa cobre este PC e exclui o auto-review. Nos logs locais,
o cálculo usa a tarifa padrão e, quando aplicável, a escrita de cache de 5 min.
A conversão usa a [cotação de venda do Banco Central](https://dadosabertos.bcb.gov.br/dataset/1-taxa-de-cambio---livre---dolar-americano-venda---diario)
do dia ou a última disponível antes dele. O valor é uma referência de uso, não
uma cobrança adicional da assinatura.
No tooltip, o total por modelo e origem inclui a escrita de cache. O cache total
aparece à direita dos tokens, abaixo da origem. Campos ausentes aparecem como
indisponíveis.

| Provedor | Fonte |
|----------|-------|
| Claude   | `~/.claude/projects/**/*.jsonl` (`usage` de cada resposta). A criação de cache vem separada da entrada. |
| Codex    | `~/.codex/sessions/**/rollout-*.jsonl` (`token_usage_record` ou `token_count` nos logs antigos). O total inclui a leitura, que é subtraída uma vez. |
| Copilot  | `~/.copilot/session-state/*/events.jsonl` (`session.usage_record` por chamada). Nos logs antigos, a entrada e o cache são distribuídos pelas respostas ao encerrar a sessão. Até lá, conta só a saída. |

#### Claude Code pelo New Relic

Em **Configurar → Claude → Histórico pelo New Relic**, informe o Account ID, a
região e a User key do NerdGraph. O Windows cifra a chave para o usuário atual.
**Abrir guia** abre o HTML que acompanha o executável. **Testar conexão e envio**
usa os campos atuais antes de salvar, mostra as origens do mês e verifica se uma
métrica de diagnóstico enviada com a chave do Claude deste PC chega à mesma conta.
O teste fica fora do gráfico e não inicia uma tarefa na nuvem.
**Abrir settings.json do Claude** abre a configuração local no Bloco de Notas.
Para renomear o PC, edite **Nome do PC** e clique em **Salvar**. O TokenBar
atualiza `tokenbar.device` em `env.OTEL_RESOURCE_ATTRIBUTES` no arquivo do Claude.
Use de 1 a 24 letras ASCII, números, hífens ou sublinhados. `Nuvem` é reservado.
Inicie uma nova sessão do Claude Code para aplicar a alteração.
O novo nome vale para as próximas métricas. O histórico conserva o nome anterior.
Configure cada computador separadamente. Para mudar a chave, substitua o valor
na tela e salve. O TokenBar consulta a métrica `claude_code.token.usage` por dia,
modelo, tipo de token e origem (`tokenbar.device`). Passe o mouse sobre uma
barra para ver a divisão por origem.

O gráfico começa na primeira data com métricas do mês. O New Relic contabiliza
as sessões que exportam métricas desde a configuração. O painel usa somente essa
fonte quando há dados, para evitar somar as mesmas chamadas dos logs locais.
Quando a consulta falha ou ainda está vazia, o painel informa o uso dos logs.

Para ativar a coleta em outro PC, mescle os campos abaixo em `env` de
`~/.claude/settings.json`, preservando as opções existentes. Use um nome
diferente em cada PC e uma **License key** de ingestão da mesma conta.
O exemplo usa a região dos EUA. Reinicie as sessões do Claude Code após salvar.

```json
{
  "env": {
    "CLAUDE_CODE_ENABLE_TELEMETRY": "1",
    "OTEL_METRICS_EXPORTER": "otlp",
    "OTEL_LOGS_EXPORTER": "none",
    "OTEL_TRACES_EXPORTER": "none",
    "OTEL_EXPORTER_OTLP_METRICS_PROTOCOL": "http/protobuf",
    "OTEL_EXPORTER_OTLP_METRICS_ENDPOINT": "https://otlp.nr-data.net/v1/metrics",
    "OTEL_EXPORTER_OTLP_METRICS_HEADERS": "api-key=SUBSTITUA_PELA_LICENSE_KEY",
    "OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE": "delta",
    "OTEL_METRICS_INCLUDE_ACCOUNT_UUID": "false",
    "OTEL_METRICS_INCLUDE_SESSION_ID": "false",
    "OTEL_LOG_TOOL_DETAILS": "0",
    "OTEL_RESOURCE_ATTRIBUTES": "tokenbar.device=PC-2"
  }
}
```

O arquivo de configuração do Claude contém a chave de envio em texto simples.
Mantenha-o privado. Para sessões cloud, use um encaminhador que guarde a chave
fora do ambiente e identifique as métricas com `tokenbar.device=Nuvem`.

#### Claude Code em dois PCs por pasta compartilhada

Para somar os registros do Claude Code, crie uma pasta privada sincronizada entre
os PCs. Nos dois computadores, adicione `historyFolder` ao provedor `claude` em
`settings.json`, apontando para a pasta correspondente em cada máquina. Exemplo:

```json
{ "id": "claude", "enabled": true, "historyFolder": "D:\\Sync\\TokenBar" }
```

Use uma pasta por conta e nomes de computador distintos. Cada PC grava um JSON por
mês com data, modelo, contagens de tokens e identificador de resposta com hash.
O TokenBar deduplica respostas copiadas entre máquinas e mostra quantos PCs
contribuíram. A atualização depende da sincronização da pasta e do TokenBar em
cada PC. O histórico inclui os registros disponíveis nos arquivos locais, inclusive
se houver mais de uma conta no mesmo perfil. Respostas sem identificador ficam
só no PC de origem. As tarefas cloud sem registros locais entram nos limites do
plano, mas ficam fora do gráfico mensal. Para desativar a sincronização, remova
`historyFolder` dos dois PCs. Os arquivos já compartilhados ficam na pasta.

## Atividade dos agentes

Uma bolinha no ícone indica sessões: **azul pulsando** = rodando; **âmbar** = precisa de você
(aprovação/pergunta) ou terminou e ainda não foi vista. O painel lista as sessões em "Sessões".
"Concluída" some quando você fecha o painel do TokenBar.

| Provedor | Fonte |
|----------|-------|
| Claude Code | `~/.claude/sessions/<pid>.json` (`status`: `busy` / `idle` / `waiting`). Concluída = passou de `busy` para `idle`. |
| Codex | Rodando = log da conversa (`~/.codex/sessions/**/rollout-*.jsonl`) escrito nos últimos 45 s. Concluída/aguardando = eventos do `notify` do Codex. |

Para receber os eventos, o TokenBar se encaixa no `notify` do `~/.codex/config.toml`, mantendo o
programa que já estava lá (o computer-use do app do Codex) depois de `--then`:

```toml
notify = [ "D:\\Programs\\TokenBar\\TokenBar.exe", "--codex-notify", "--then", "<programa original>", "<args>" ]
```

Ele confere isso a cada minuto (o app do Codex pode reescrever a linha ao se atualizar). Backup do
original: `config.toml.tokenbar-backup`. Para desfazer, use `"codexNotify": false` no `settings.json`
e recarregue as configurações: o original volta. Eventos ficam em
`%LOCALAPPDATA%\TokenBar\codex-events.jsonl`.

Se o `notify` do Codex já encaminhar eventos ao TokenBar por `--previous-notify`, o app mantém essa
cadeia em vez de envolvê-la novamente. Como proteção, a manutenção do `notify` é suspensa e registrada
no log quando `config.toml` ultrapassa 1 MiB; nesse caso a leitura do nome do modelo também é suspensa.

A última leitura fica em cache (`%LOCALAPPDATA%\TokenBar\cache.json`, junto do `log.txt`); se o
horário de reset passar, a janela aparece zerada mesmo sem nova leitura.

Para limitar consumo anormal de RAM, o app verifica sua memória residente a cada 30 segundos.
Após pelo menos 10 minutos de execução, três medições consecutivas de 1 GiB ou mais provocam um
reinício preventivo. O motivo e eventuais falhas são registrados em `%LOCALAPPDATA%\TokenBar\log.txt`.
O intervalo mínimo de 10 minutos também evita reinícios contínuos se o consumo voltar a subir.

## settings.json

Fica ao lado do `TokenBar.exe` (se a pasta não for gravável, em `%APPDATA%\TokenBar`).
Depois de editar: botão direito → **Recarregar configurações**.

```json
{
  "refreshMinutes": 5,
  "anchor": "Tray",
  "offset": 10,
  "autoPlace": false,
  "providers": [
    { "id": "claude", "enabled": true },
    { "id": "codex", "enabled": true },
    { "id": "grok", "enabled": true, "command": "python C:\\scripts\\grok_usage.py" },
    { "id": "antigravity", "enabled": true }
  ]
}
```

| Campo | Significado |
|-------|-------------|
| `refreshMinutes` | Intervalo de atualização (1–120). Abrir o painel também atualiza se a última leitura tiver mais de 1 min. |
| `anchor` | De onde `offset` é medido: `Tray` (início da bandeja; acompanha ícones que aparecem/somem), `Left` ou `Right` (bordas da barra). |
| `offset` | Distância da borda, em pixels lógicos. Muda sozinho quando você arrasta o widget. |
| `autoPlace` | `true` faz procurar um espaço livre na próxima abertura (depois volta a `false`). |
| `flyoutOpacity` | Opacidade do fundo translúcido do painel, 0–100 (padrão 60). Sem efeito se "Efeitos de transparência" do Windows estiver desligado. |
| `codexNotify` | `true` (padrão) encaixa o TokenBar no `notify` do Codex; `false` restaura o original. |
| `providers` | Ordem = ordem na barra e no painel. `enabled: false` esconde o provedor. |
| `command` / `file` | Substituem o provedor nativo por um comando (lê o stdout) ou arquivo JSON no formato abaixo. |
| `cookie` / `model` | Só Grok (experimental): cookie de sessão do grok.com e modelo consultado. |

Formato aceito por `command`/`file`:

```json
{
  "subtitle": "Grok 4.7 · X Premium+",
  "note": "Sem janela de 5 horas neste plano",
  "resetCredits": 3,
  "resetCreditsExpireAt": "2026-10-22T19:26:00-03:00",
  "windows": [
    { "label": "Créditos semanais", "usedPercent": 2, "resetsAt": "2026-10-27T14:31:00-03:00",
      "kind": "weekly", "primary": true }
  ]
}
```

`kind`: `session` (5h), `weekly` ou `other`. `headline: true` escolhe qual janela vai para a barra.
