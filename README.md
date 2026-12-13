# Traffic Settings

Mod independente para Cities: Skylines II. Desative o Traffic no conjunto ativo antes de iniciar o jogo. Extraia os três arquivos de `dist/TrafficSettings.zip` diretamente em `%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods\TrafficSettings`, substituindo a versão anterior deste projeto.

O código C# fica em `src/` e a interface em `ui/`. O pacote fica em `dist/`.

## Editar um cruzamento

Clique no ícone de semáforo no canto superior esquerdo e escolha um editor. Aproxime a câmera e clique no marcador de um cruzamento com pelo menos três segmentos de rua. Clique novamente no ícone para fechar.

- **Editar ocorrências** mostra as trajetórias em azul. Clique na entrada, que fica amarela. Escolha **+** verde na saída para criar ou liberar uma conexão. Use **−** vermelho para proibir a conversão. Clique em outra entrada para trocar de faixa.
- O mod solicita ao jogo a atualização das setas e placas ao mudar uma conexão ou prioridade. Para um cruzamento editado em versões anteriores, selecione-o e clique em **Atualizar sinalização**.
- **Editar prioridades** mostra um botão por faixa. Clique nele e escolha a regra para todas as saídas daquela faixa. O símbolo **?** indica regras mistas. Os botões desaparecem ao fechar a ferramenta. O jogo decide quais placas e marcações a via comporta.

**Remover retornos** bloqueia todos os retornos ativos do cruzamento selecionado, mesmo com uma faixa em foco. O botão fica desabilitado quando todos estão inativos. O tracejado vermelho indica um retorno bloqueado ou disponível para criação. Para liberar um retorno, selecione a entrada em **Editar ocorrências** e clique no **+** da saída de volta à mesma rua.

O editor cria curvas entre entradas e saídas de carro já presentes no cruzamento com acesso compatível, sem semáforo, trilhos ou faixas exclusivas de transporte público. Rotatórias e acessos laterais ficam fora da edição. A prioridade fica bloqueada em cruzamentos com semáforo.

## As regras ficam guardadas

O jogo reconstrói as faixas de um cruzamento sempre que algo muda por perto, e também sozinho de tempos em tempos. Essa reconstrução apagava as edições. Desde a versão 0.7.0 o mod guarda no próprio cruzamento o estado de cada movimento (liberado ou proibido, prioridade, conexões criadas) e o reaplica em até meio segundo sempre que o jogo desfaz. As regras são salvas junto com a cidade.

- Um cruzamento passa a ser guardado na primeira edição feita nele com esta versão. Cruzamentos editados em versões anteriores precisam de uma edição qualquer para entrar.
- Se a via mudar a ponto de uma faixa deixar de existir (demolição, troca do tipo de rua), a regra daquela faixa é descartada. As demais continuam.
- Para voltar ao comportamento do jogo numa faixa, escolha a regra **normal** e libere as conversões com **+**.
- O registro `Logs\TrafficSettings.log` anota cada reaplicação (`Regras reaplicadas no cruzamento ...`).

## Compilar e conferir

Use `dotnet build -c Release`. Para outra biblioteca, passe `-p:GameManagedPath="D:\Caminho\Cities Skylines II\Cities2_Data\Managed"`. Os arquivos de execução em `bin/Release/net48` são TrafficSettings.dll, TrafficSettings.css e TrafficSettings.mjs.

Para validar no jogo, abra uma cópia da cidade, confira as prioridades existentes, altere uma única entrada e observe os veículos. Bloqueie e libere uma conversão. Salve a cópia e recarregue para conferir se as regras persistiram.

