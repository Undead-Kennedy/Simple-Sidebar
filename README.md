# Simple-Sidebar

Barra lateral para a área de trabalho do Windows, com pastas (submenus) e atalhos dentro delas.

- A barra reserva a faixa da tela (AppBar): os ícones da área de trabalho e as janelas maximizadas ficam fora dela. Janelas comuns podem ser arrastadas por cima.
- Uma **pasta raiz** (configurável) guarda tudo: subpastas viram submenus e arquivos `.lnk` / `.url` viram atalhos. Você também pode organizar pelo Explorer; a barra se atualiza sozinha.
- **Arrastar e soltar**
  - Um atalho (`.lnk` / `.url`) solto na barra ou em uma pasta é **movido** para a pasta equivalente.
  - Um programa, arquivo ou pasta solto (que não seja atalho) ganha um **novo atalho** na pasta de destino; o original não é tocado.
  - Itens da própria barra podem ser arrastados entre pastas.
- Clique direito: nova pasta, renomear, excluir (vai para a Lixeira), mostrar no Explorer.
- **Duas visualizações** (engrenagem → Visualização): *Lista*, em árvore com submenus, e *Ícones grandes*, em grade com o nome embaixo. Nos ícones grandes uma pasta abre ao clicar, mostrando só o conteúdo dela; a seta ← no topo volta um nível. Arrastar e soltar funciona nas duas: soltar sobre uma pasta move para ela, e soltar em área vazia vai para a pasta aberta.
  - **Coluna única** (Visualização → Coluna única): nos ícones grandes, mostra um ícone por linha e a barra encolhe para a largura exata dele (o nome da pasta aberta passa para uma linha abaixo dos botões). Nas outras visões a largura escolhida em "Largura" continua valendo.
- **Ícone das pastas:** clique direito numa pasta → *Alterar ícone da pasta…* (aceita `.ico`, imagens `.png/.jpg/.bmp/.gif`, `.exe/.dll` e atalhos); *Restaurar ícone padrão* desfaz. Vale para as duas visões. O ícone é guardado dentro da própria pasta (`desktop.ini` + `folder-icon.ico` ocultos), então acompanha a pasta ao movê-la e o Explorer mostra o mesmo ícone.
- Engrenagem: escolher a pasta raiz, visualização, lado (chave *Aninhado à esquerda / à direita*), largura, ocultar automaticamente, iniciar com o Windows, sair.
- **Ocultar automaticamente:** a barra fica escondida e desliza para dentro ao encostar o mouse na borda da tela; some de novo meio segundo depois de o mouse sair. Nesse modo ela não reserva espaço, então abre por cima dos ícones da área de trabalho. Fica aberta enquanto há menu, diálogo ou arrasto em andamento. Os 25% de cima da borda não abrem a barra, para não atrapalhar os botões de fechar das janelas maximizadas. Com um programa em **tela cheia** no primeiro plano (jogo, vídeo, apresentação) a barra não abre, mesmo encostando na borda, e se estiver aberta ela recolhe.
- **Abrir junto com o menu Iniciar** (só no modo de ocultar automaticamente): ao abrir o Iniciar, a barra aparece também. Se os dois ocupariam o mesmo espaço (Iniciar à esquerda e barra à esquerda, por exemplo), ela abre encostada ao lado do menu. Vale para o Iniciar do próprio Windows; substitutos como Open-Shell não são detectados.
  - **Não abrir pelas laterais** (sub-opção): o mouse na borda deixa de abrir a barra, que passa a aparecer só com o Iniciar. Só pode ser marcada com a opção acima ligada e é desmarcada junto com ela.

A pasta padrão é `Documentos\Simple-Sidebar Atalhos`. As configurações ficam em `%APPDATA%\Simple-Sidebar\settings.json`.

## Atualizações

O executável publicado procura, ao abrir, uma versão mais nova nas [releases](https://github.com/Undead-Kennedy/Simple-Sidebar/releases) e pergunta antes de instalar; também dá para procurar em ⚙ → *Procurar atualizações*. O arquivo baixado é conferido pelo hash SHA-256 informado pelo GitHub.

Para lançar uma versão: aumente `<Version>` no `Simple-Sidebar.csproj`, publique o `.exe` (abaixo) e crie uma release com a tag `vX.Y.Z` e o arquivo `Simple-Sidebar.exe` anexado.

## Executar

Requer o .NET 8 SDK (ou Runtime, para o executável publicado).

```bash
dotnet run
```

Para gerar um `.exe` único:

```bash
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```
