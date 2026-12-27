# TokenBar

O **TokenBar** é um widget para a barra de tarefas do Windows 11 que mostra quanto da sua cota de IA você já usou e quando o limite se renova. Com um clique, você vê o histórico de tokens por dia e modelo. Com o New Relic, também pode reunir o uso do Claude Code em vários computadores e na nuvem.

[Instalação](#instalação) · [Configuração](#configuração) · [New Relic](#claude-code-com-new-relic) · [Solução de problemas](#solução-de-problemas)

## Como funciona

<img src="docs/images/barra-de-tarefas.png" alt="Widget na barra de tarefas com 16% de uso do Claude e 3% do Codex" width="198">

Na barra, o número ao lado de cada ícone representa a porcentagem da cota consumida. O TokenBar mostra a janela de 5 horas quando disponível. Um **s** sobrescrito indica a janela semanal. Em planos com outras cotas, o indicador acompanha o limite principal do provedor.

![Painel do TokenBar com limites, horários de renovação, consumo mensal e tabela de modelos para Claude e Codex](docs/images/painel.png)

O gráfico vai do dia 1º do mês até hoje. O total mensal e as barras diárias somam **leitura** (entrada nova, em azul) e **escrita** (saída gerada, em verde), sem cache. A tabela mostra o cache de cada modelo em uma coluna própria.

Passe o mouse sobre uma barra para consultar o dia. O detalhe mostra a divisão por modelo e origem, o cache total e, quando disponível, uma estimativa em reais.

<img src="docs/images/detalhe-diario.png" alt="Detalhe diário com leitura, escrita, cache e custo estimado por dia, com uso no PC-1, no PC-2 e na nuvem" width="346">

O total de tokens de cada modelo no detalhe diário inclui a escrita de cache. O campo **Cache total** soma leitura e escrita de cache. A estimativa em reais considera o cache e usa a cotação de venda do dólar do dia ou a última disponível. Ela representa o custo de referência do uso, sem indicar cobrança adicional da assinatura. [Cotação do Banco Central](https://dadosabertos.bcb.gov.br/dataset/1-taxa-de-cambio---livre---dolar-americano-venda---diario)

*As capturas mostram a interface do TokenBar com dados de demonstração.*

## Instalação

1. Baixe o [TokenBar para Windows 11 x64](https://github.com/luciano-andrade-isi/token-bar/releases/latest/download/TokenBar-win-x64.zip).
2. Extraia o ZIP em uma pasta de sua escolha. Mantenha o executável e o guia HTML juntos.
3. Execute `TokenBar.exe` e clique no widget para abrir o painel. O pacote inclui o .NET 8.

Para atualizar, abra **Configurar → Verificar atualizações**. Se houver uma versão nova, clique em **Atualizar para v…**. O TokenBar verifica o SHA-256 do ZIP, substitui o executável e o guia e reinicia na mesma pasta. O processo preserva o `settings.json`. Salve as alterações pendentes antes de atualizar.

Em versões antigas sem esse botão, escolha **Sair** no menu do widget e extraia o ZIP na mesma pasta.

### Compilar pelo código-fonte

O projeto usa **WPF e .NET 8**. Para compilar, instale o [SDK do .NET 8 para Windows x64](https://dotnet.microsoft.com/download/dotnet/8.0) e o [Git](https://git-scm.com/download/win).

Abra o PowerShell e execute os comandos abaixo. A primeira compilação restaura as dependências do NuGet.

```powershell
git clone https://github.com/luciano-andrade-isi/token-bar.git
cd token-bar
dotnet publish .\src\TokenBar.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o .\bin\TokenBar
.\bin\TokenBar\TokenBar.exe --open
```

O TokenBar cria o `settings.json` na primeira execução. Para levar o aplicativo a outro PC, copie **TokenBar.exe** e **Guia-TokenBar-New-Relic.html** para a mesma pasta. Configure as credenciais em cada computador.

Para explorar a interface com dados fictícios, encerre a instância atual pelo menu **Sair** e execute `.\bin\TokenBar\TokenBar.exe --demo --open`. Ao atualizar o aplicativo, encerre-o antes de repetir o comando de publicação.

## Configuração

Clique no widget e escolha **Configurar**. Ative os provedores que você usa, ajuste a ordem pelas setas e clique em **Salvar**. O intervalo padrão é de 5 minutos. Para atualizar imediatamente, use **Atualizar** no painel ou **Atualizar agora** no menu do botão direito.

| Provedor | Como conectar | Histórico de tokens |
| --- | --- | --- |
| Claude Code | Entre com sua assinatura pelo Claude Code. O TokenBar usa as credenciais locais. | Registros deste PC ou métricas do New Relic. |
| Codex | Entre com sua conta ChatGPT no Codex. | Registros deste PC. O total da conta não tem a divisão entre leitura, escrita e cache. |
| GitHub Copilot | Entre no aplicativo ou CLI do Copilot para gravar a credencial no Windows. | Sessões locais disponíveis. |
| Antigravity | Mantenha o aplicativo aberto para o TokenBar consultar o serviço local. | Cotas disponíveis no aplicativo. |
| Grok | Informe um comando ou arquivo JSON em **Configurar**. | Limites fornecidos pela integração. |

Arraste o widget horizontalmente para posicioná-lo ou use **Reposicionar automaticamente** no menu do botão direito. O painel também permite ativar **Iniciar com o Windows**.

Para Claude e Codex, o ponto azul indica atividade e o âmbar indica uma sessão que pede atenção ou revisão. A opção **Integrar com o notify do Codex** vem ativada por padrão. Ela adiciona o TokenBar ao `notify` de `~/.codex/config.toml`, preservando o comando anterior. Desative essa opção e salve para restaurá-lo.

O arquivo de configuração fica ao lado do executável ou em `%APPDATA%\TokenBar` quando a pasta do aplicativo não permite gravação. Mantenha o arquivo privado. Consulte a [referência de configuração](src/README.md#settingsjson) para exemplos de JSON e integrações por comando ou arquivo.

## Claude Code com New Relic

O New Relic é opcional. O Claude Code envia métricas por OpenTelemetry e o TokenBar consulta o histórico da mesma conta. A coleta começa quando você ativa o envio. Para reunir dois computadores, repita os passos de configuração em cada um com nomes distintos.

O [guia HTML](Guia-TokenBar-New-Relic.html) tem links por região e blocos prontos para copiar. Para usá-lo, abra o arquivo no navegador ou clique em **Abrir guia** nas configurações do Claude.

### 1. Obtenha as chaves

Crie uma [conta gratuita no New Relic](https://newrelic.com/signup) ou use uma existente. Abra **API Keys** na região da conta e anote o número em **Account**. [Estados Unidos](https://one.newrelic.com/api-keys) · [Europa](https://one.eu.newrelic.com/api-keys)

Em **Create a key**, escolha o tipo de chave conforme a finalidade.

| Tipo | Onde usar |
| --- | --- |
| **User** | No TokenBar, para consultar métricas via NerdGraph. |
| **Ingest - License** | No Claude Code, para enviar métricas. Use uma chave por origem para poder revogá-la separadamente. |

Copie o valor completo de cada chave. Se o valor estiver mascarado, use o procedimento do [guia HTML](Guia-TokenBar-New-Relic.html) para consultá-lo pelo NerdGraph. [Documentação sobre chaves](https://docs.newrelic.com/docs/apis/intro-apis/new-relic-api-keys/)

### 2. Ative o envio no Claude Code

Abra `%USERPROFILE%\.claude\settings.json` ou o `settings.json` da pasta definida por `CLAUDE_CONFIG_DIR`. No TokenBar, **Configurar → Claude → Abrir settings.json do Claude** abre o arquivo existente no Bloco de Notas. Se o arquivo ainda não existir, crie-o com o bloco completo abaixo.

Se o arquivo já tiver configurações, incorpore os campos abaixo ao objeto `env` existente. Preserve as outras opções e evite duplicar `env`. Substitua `SUA_LICENSE_KEY` pela chave **Ingest - License** e escolha um nome para este PC.

```json
{
  "env": {
    "CLAUDE_CODE_ENABLE_TELEMETRY": "1",
    "OTEL_METRICS_EXPORTER": "otlp",
    "OTEL_LOGS_EXPORTER": "none",
    "OTEL_TRACES_EXPORTER": "none",
    "OTEL_EXPORTER_OTLP_METRICS_PROTOCOL": "http/protobuf",
    "OTEL_EXPORTER_OTLP_METRICS_ENDPOINT": "https://otlp.nr-data.net/v1/metrics",
    "OTEL_EXPORTER_OTLP_METRICS_HEADERS": "api-key=SUA_LICENSE_KEY",
    "OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE": "delta",
    "OTEL_METRICS_INCLUDE_ACCOUNT_UUID": "false",
    "OTEL_METRICS_INCLUDE_SESSION_ID": "false",
    "OTEL_LOG_TOOL_DETAILS": "0",
    "OTEL_RESOURCE_ATTRIBUTES": "tokenbar.device=PC-1"
  }
}
```

Para a região **Europa**, use `https://otlp.eu01.nr-data.net/v1/metrics`. A chave de envio fica em texto simples no arquivo do Claude. Mantenha-o fora de repositórios e pastas compartilhadas. [Endpoints do New Relic](https://docs.newrelic.com/docs/opentelemetry/best-practices/opentelemetry-otlp/)

O Claude Code exporta métricas de tokens e custo. Elas podem incluir o e-mail da conta e identificadores de uso. O exemplo desativa o envio de logs e rastreamentos. [Atributos das métricas do Claude Code](https://code.claude.com/docs/en/monitoring-usage#available-metrics-and-events)

### 3. Conecte o TokenBar

<img src="docs/images/new-relic.png" alt="Configurações do Claude no TokenBar com o histórico pelo New Relic ativado, ID de exemplo, chave mascarada e botões de teste e ajuda" width="319">

1. Em **Configurar → Claude**, ative **Histórico pelo New Relic**.
2. Preencha **Account ID** e **User key de consulta**. Ative **Região Europa** apenas se a conta estiver nessa região. O Windows cifra a chave de consulta para o usuário atual.
3. Confira **Nome do PC** e clique em **Salvar**. Para alterar a origem, use até 24 letras ASCII, números, hífens ou sublinhados. Reserve `Nuvem` para as tarefas cloud.
4. Clique em **Testar conexão e envio**. O teste consulta o histórico e envia uma métrica de diagnóstico deste PC, fora da contagem de tokens.
5. Inicie uma **nova sessão** do Claude Code, envie uma mensagem e aguarde alguns minutos. Atualize o painel e passe o mouse sobre a barra do dia. O nome novo vale para as próximas sessões.

### 4. Inclua as tarefas na nuvem

Repita esta etapa em cada ambiente usado pelas tarefas. No [Claude Code na web](https://claude.ai/code), edite o ambiente pelo seletor. No Claude Desktop, abra uma sessão cloud e escolha **… → Mais → Editar ambiente**.

1. Em **Acesso à rede**, adicione `otlp.nr-data.net` para os EUA ou `otlp.eu01.nr-data.net` para a Europa. Preserve os domínios existentes.
2. Em **Variáveis de ambiente**, use os mesmos campos da etapa 2 no formato `NOME=valor`, um por linha. O [guia HTML](Guia-TokenBar-New-Relic.html) gera esse bloco. Defina `OTEL_RESOURCE_ATTRIBUTES=tokenbar.device=Nuvem`.
3. Salve, inicie uma tarefa nova e confira a origem **Nuvem** no tooltip. O botão de teste do TokenBar confirma apenas o envio local.

> **Atenção à chave de envio.** Quem usa o ambiente cloud pode ler suas variáveis. A Anthropic recomenda manter credenciais fora delas. Em ambientes compartilhados, use um coletor que guarde a chave. Se optar por envio direto em um ambiente privado, use uma chave de ingestão exclusiva para a nuvem. [Telemetria do Claude Code](https://code.claude.com/docs/en/monitoring-usage#telemetry-from-cloud-sessions-and-claude-tag)

## Solução de problemas

- **O widget sumiu.** Confira se a barra de tarefas está oculta ou se há um aplicativo em tela cheia. Use o ícone da bandeja para abrir o painel ou reposicionar o widget.
- **O New Relic ainda não mostra dados.** Confirme a região, o tipo das chaves e o nome da origem. Inicie uma sessão nova após mudar a configuração. Enquanto o histórico estiver vazio ou a consulta falhar, o TokenBar usa os registros locais.
- **O teste passou, mas a nuvem não aparece.** Verifique o ambiente escolhido para a tarefa, o domínio permitido e as variáveis de telemetria. O teste local não inicia uma sessão na nuvem.
- **Um valor de cache aparece como traço.** O registro disponível não contém todos os campos necessários para calcular o total.

Para consultar os detalhes técnicos, as fontes de dados e as alternativas de sincronização, veja a [documentação do aplicativo](src/README.md). O log fica em `%LOCALAPPDATA%\TokenBar\log.txt`.
