# Steve

Steve é uma ilha dinâmica para o Windows. Ela fica no monitor que você escolher e dá acesso ao Spotify, ao seu agente de código, ao ditado e a um resumo do sistema.

## Baixar

1. Abra [GitHub Releases](https://github.com/leoziN77/steve/releases/latest).
2. Em **Assets**, baixe **Steve.exe** para Windows 10 ou 11 de 64 bits (x64). O arquivo já inclui o .NET Desktop e o modelo local de voz.
3. Abra o executável. Clique nos olhos para expandir e use a engrenagem para abrir as configurações.

Se já usa uma versão da Steve, termine a conversa com o agente, clique com o botão direito na ilha e escolha **Sair da Steve** antes de abrir o executável novo.

Para conferir a integridade do download, compare o resultado deste comando com **Steve.exe.sha256**, disponível no mesmo release.

```powershell
Get-FileHash ./Steve.exe -Algorithm SHA256
```

## Vincular Codex ou Claude Code

| Agente | Como configurar |
| --- | --- |
| **Codex** | [Instale o Codex CLI](https://developers.openai.com/codex/cli) e rode `codex login` no terminal. Escolha **Entrar com ChatGPT** no fluxo oficial ou use o método de autenticação suportado pela sua conta. |
| **Claude Code** | [Instale o Claude Code nativo para Windows](https://code.claude.com/docs/en/setup) e configure uma chave própria da [Claude Console](https://platform.claude.com/) ou um [provedor compatível](https://code.claude.com/docs/en/third-party-integrations). Para usar a Claude Console, configure `ANTHROPIC_API_KEY` no ambiente do seu usuário do Windows e reabra a Steve. A integração pública usa acesso por API ou provedor. [Política de integração da Anthropic](https://code.claude.com/docs/en/legal-and-compliance) |

Se quiser conferir pelo terminal, rode `codex login status` para Codex ou `claude auth status` para Claude Code. Se o CLI acabou de ser instalado ou configurado, feche e reabra a Steve antes de verificar a conexão.

1. Abra **Configurações → Agentes**, selecione seu agente e clique em **Verificar conexão**.
2. Volte à ilha, abra o cartão do agente e selecione a pasta de trabalho do projeto.
3. Digite sua pergunta e pressione **Enter**. Use **Shift + Enter** para escrever em mais de uma linha.
4. Quando o agente enviar um pedido de aprovação, clique em **Revisar** para conferir os detalhes e escolha **Recusar** ou **Aprovar uma vez**. As permissões já configuradas no CLI continuam valendo.

A escolha de agente vale para a próxima conversa. Para trocar durante uma sessão, clique em **Encerrar** no cartão e abra outra. A Steve usa as credenciais disponíveis no CLI e não pede que você cole senhas ou chaves na ilha.

## Ditado por voz

1. Em **Configurações → Ditado**, ative **Ativar o atalho de ditado**.
2. Escolha **Ctrl esquerdo**, **Ctrl direito**, **Alt esquerdo** ou **Alt direito** (AltGr), e o idioma. Português vem selecionado.
3. Em **Microfone de entrada**, escolha um dispositivo ou mantenha **Padrão do Windows**. Clique em **Testar microfone** e fale para conferir o nível. Use **↻** para detectar dispositivos recém-conectados.
4. Clique no campo em que quer escrever, por exemplo no Codex ou no WhatsApp Web, e segure a tecla escolhida enquanto fala. Combinações como Ctrl+C continuam disponíveis.
5. Solte a tecla. O microfone para, e a Steve insere no campo o que ouviu até esse momento. A ilha mostra ondas durante a gravação e fica aberta se o campo em uso estiver nela.
6. Pressione **Esc** para cancelar antes de o texto ser inserido.

O teste do microfone mede apenas o nível de entrada. Quando o microfone escolhido é desconectado, selecione outra entrada na Steve. O ditado precisa de acesso ao microfone para aplicativos da área de trabalho. O Whisper processa a voz no seu PC, sem gravar arquivos de áudio ou enviá-los a um servidor. O texto é digitado no campo editável em foco, com campos marcados como senha excluídos. A Steve não pressiona Enter.

## Pela ilha

- **Monitor**. Em **Monitor e início**, escolha a tela, ajuste a distância do topo e ative, se quiser, a inicialização recolhida com o Windows ou a ocultação em tela cheia.
- **Spotify**. Comece a ouvir no aplicativo para Windows. A ilha mostra a capa e os controles. Quando a faixa pausa, os cartões voltam e o botão ao lado da engrenagem reabre o player.
- **Semana e Sistema**. Veja solicitações por projeto, uma semana por vez, ou acompanhe CPU, memória e os processos que mais usam RAM. O resumo lê o histórico local do Codex e conta as solicitações feitas pela Steve com os dois agentes.
- **Clima e conversão**. Selecione a cidade para ver horário, data e temperatura. Arraste uma imagem para convertê-la em PNG ou JPEG.

Preferências e contagens das conversas iniciadas na Steve ficam em `%LOCALAPPDATA%\Steve`. A busca de cidade e a previsão usam [Open-Meteo](https://open-meteo.com/). Spotify usa a sessão de mídia do Windows, e cada agente se comunica pelo próprio CLI.

## Compilar no Windows

Instale o SDK do .NET 10 e execute, na raiz do repositório:

```powershell
.\scripts\publish.ps1
```

O script baixa o modelo multilíngue do Whisper, confere seu SHA-256 e gera **dist/Steve.exe** e **dist/Steve.exe.sha256**. Para desenvolver sem incluir o modelo, use `dotnet build`. Se o runtime de voz da sua máquina exigir o Visual C++, use o [redistribuível x64 oficial da Microsoft](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist).

Créditos e avisos das dependências em [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
