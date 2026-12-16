# BIMinFormation

[English](README.md) | **Português**

Plugin do Revit para a informação do IFC dentro do Revit: para o projeto, os elementos espaciais e cada elemento,
mostra todos os campos que o esquema IFC define para a entidade, como o exportador do Revit os escreve, e grava os
valores nos parâmetros que o exportador lê. Os arquivos `.ids` ([buildingSMART IDS 1.0](https://github.com/buildingSMART/IDS))
são opcionais: com eles, o plugin destaca o que exigem e confere o modelo e o IFC contra eles. A interface está em
português do Brasil e em inglês.

![A janela Dados: os campos de uma porta, com o que as fichas exigem e a situação de cada um](docs/images/dados.png)

> **Beta.** O plugin passa pelas suítes de testes automáticos no Revit 2026 e 2027, mas ainda não foi usado em projetos
> reais. Relate os problemas em [Issues](https://github.com/dglsdws/BIMinFormation/issues).

## O que faz

- **Dados**: uma janela com três abas, **Projeto**, **Espaciais** (terreno, edifício, pavimentos, ambientes) e
  **Elementos** (árvore entidade → tipo → elemento). Para o item escolhido, todos os campos da entidade no esquema IFC,
  com de onde o exportador tira cada um; filtros **Exigidos**, **Pendentes** e **Todos**; classificação (entidade, tipo
  predefinido, códigos); copiar e colar entre itens; vincular um campo a outro parâmetro do Revit; colorir a vista pelo
  que está pendente. A janela acompanha a seleção do Revit.

  ![O modelo colorido pelo que está pendente](docs/images/colored-view.png)

- **Pré-validação** (com `.ids`): confere as fichas no modelo antes de exportar (passa, falha, a conferir) e, com
  **Conferir no IFC**, exporta um IFC temporário e avalia as fichas nele. Gera pendências em CSV, BCF e relatório.

  ![Pré-validação: cada ficha, os elementos dela e o motivo de cada falha](docs/images/prevalidacao.png)

- **Exportar IFC**: quem grava o arquivo IFC é o próprio exportador IFC do Revit, não o plugin. A janela do plugin
  prepara esse exportador e o executa: versão IFC, vista do IFC4 (Design Transfer ou Reference), uma configuração base
  do projeto, a opção **Exportar higienizado**, que deixa só os conjuntos que as fichas pedem, e o arquivo de destino.
  **Opções avançadas...** abre a janela de exportação do Revit com essa preparação.

  ![A janela Exportar IFC](docs/images/exportar.png)

- **Configurações**: a fonte dos `.ids` (um arquivo ou uma pasta), o esquema IFC alvo, idioma e tema, e manutenção
  (importar e exportar o perfil, limpar os parâmetros do plugin).

O plugin só lê os `.ids`; nunca os altera, e nunca salva o `.rvt`.

## Versões

- Revit 2026 e 2027.
- IFC2X3, IFC4 e IFC4X3_ADD2 (o IFC 4.3 com quantidades, na Vista de Transferência de Projeto).

## Instalar

Baixe o instalador `BIMinFormation-<versão>-setup.exe` na página de [versões](https://github.com/dglsdws/BIMinFormation/releases)
e execute-o com o Revit fechado. Ele instala para o seu usuário (sem administrador) e pergunta para quais versões do
Revit; desinstala em Configurações > Aplicativos. Na primeira vez que o Revit abrir, escolha "Sempre carregar" na
pergunta sobre o add-in não assinado. Também há um `.zip` para instalar copiando uma pasta (instruções dentro dele).

## Compilar a partir do código

1. Instale o [SDK .NET 10](https://dotnet.microsoft.com/download) (Windows).
2. Compile para o ano do Revit (`2026` ou `2027`):

   ```powershell
   dotnet build src\BIMinFormation.Revit\BIMinFormation.Revit.csproj -c Release -p:RevitVersion=2027
   ```

3. Com o Revit fechado, copie de `src\BIMinFormation.Revit\bin\R2027\Release\<framework>\` (`net8.0-windows`
   no 2026, `net10.0-windows` no 2027) para `%AppData%\Autodesk\Revit\Addins\2027\`:
   o `BIMinFormation.addin` na pasta do ano e as `.dll` numa subpasta `BIMinFormation\`.

## Licença

MIT, © 2026 Douglas W. Santos. Veja [LICENSE](LICENSE).

Os nomes e definições oficiais em português das propriedades e classes do IFC 4.3 em
`src/BIMinFormation.Ids/Text/bsdd-pt-BR.txt` vêm do buildingSMART Data Dictionary (bSDD), © buildingSMART
International, sob [CC BY-ND 4.0](https://creativecommons.org/licenses/by-nd/4.0/), sem alteração; não estão sob a
licença MIT.
