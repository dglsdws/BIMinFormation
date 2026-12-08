# BIMinFormation

[English](README.md) | **Português**

Plugin do Revit que ajuda a preencher o modelo, desde a modelagem, com o que os arquivos `.ids`
([buildingSMART IDS 1.0](https://github.com/buildingSMART/IDS)) exigem do IFC. A interface está em português do Brasil e
em inglês.

## O que faz

- **Configurações**: escolhe a pasta e os arquivos `.ids` do projeto e mostra o que foi encontrado (fichas, esquema IFC,
  defeitos do arquivo). Quando as fichas aceitam mais de uma versão IFC, usa a mais nova que este Revit exporta
  completa, e você pode escolher outra.
- **Classificação**: indica, para cada elemento, a ficha do `.ids` que vale para ele (entidade IFC, tipo predefinido,
  identificação).
- **Preencher Parâmetros**: mostra o que cada ficha exige do elemento e grava os valores nos parâmetros do Revit,
  inclusive do edifício, do terreno e do projeto (Informações do projeto). O botão **Informações do projeto** edita os
  campos de projeto, edifício e autoria que todo IFC leva, mostrando onde cada um sai; **Desagrupar...** libera os
  elementos de grupos de modelo cujos valores o Revit só muda em Editar grupo.
- **Pré-validação**: confere as fichas no modelo antes de exportar (passa, falha, a conferir) e, com **Conferir no IFC**,
  exporta um IFC temporário e avalia as fichas nele. Gera pendências em CSV, BCF e relatório.
- **Exportar IFC**: abre a exportação IFC do Revit com a configuração que as fichas pedem (versão IFC, quantidades,
  conjuntos de propriedades).

O plugin só lê os `.ids`; nunca os altera.

## Versões

- Revit 2023.1, 2025, 2026 e 2027.
- IFC2X3, IFC4 e IFC4X3_ADD2. O IFC 4.3 com quantidades sai do Revit 2026 em diante (Vista de Transferência de Projeto).

## Instalar

Baixe o instalador `BIMinFormation-<versão>-setup.exe` na página de [versões](https://github.com/dglsdws/BIMinFormation/releases)
e execute-o com o Revit fechado. Ele instala para o seu usuário (sem administrador) e pergunta para quais versões do
Revit; desinstala em Configurações > Aplicativos. Na primeira vez que o Revit abrir, escolha "Sempre carregar" na
pergunta sobre o add-in não assinado. Também há um `.zip` para instalar copiando uma pasta (instruções dentro dele).

## Compilar a partir do código

1. Instale o [SDK .NET 10](https://dotnet.microsoft.com/download) (Windows).
2. Compile para o ano do Revit (`2023`, `2025`, `2026` ou `2027`):

   ```powershell
   dotnet build src\BIMinFormation.Revit\BIMinFormation.Revit.csproj -c Release -p:RevitVersion=2027
   ```

3. Com o Revit fechado, copie de `src\BIMinFormation.Revit\bin\R2027\Release\<framework>\` (`net48` no 2023,
   `net8.0-windows` no 2025 e 2026, `net10.0-windows` no 2027) para `%AppData%\Autodesk\Revit\Addins\2027\`:
   o `BIMinFormation.addin` na pasta do ano e as `.dll` numa subpasta `BIMinFormation\`.

## Licença

MIT, © 2026 Douglas W. Santos. Veja [LICENSE](LICENSE).

Os nomes e definições oficiais em português das propriedades e classes do IFC 4.3 em
`src/BIMinFormation.Ids/Text/bsdd-pt-BR.txt` vêm do buildingSMART Data Dictionary (bSDD), © buildingSMART
International, sob [CC BY-ND 4.0](https://creativecommons.org/licenses/by-nd/4.0/), sem alteração; não estão sob a
licença MIT.
