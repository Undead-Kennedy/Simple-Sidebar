using System.IO;
using System.Text.Json;

namespace SimpleSidebar;

public sealed class Settings
{
    public string RootFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Simple-Sidebar Atalhos");

    public string Edge { get; set; } = "Left";   // "Left" ou "Right"
    public int Width { get; set; } = 260;        // em DIPs
    public string View { get; set; } = "List";   // "List" (árvore) ou "Icons" (ícones grandes)
    public bool SingleColumn { get; set; }       // ícones grandes em uma coluna só, com a barra estreita
    public bool AutoHide { get; set; }           // escondida na borda; aparece ao encostar o mouse

    public bool OpenWithStart { get; set; }      // no modo oculto, aparece junto com o menu Iniciar

    public bool NoEdgeTrigger { get; set; }      // sub-opção da anterior: a borda não abre, só o Iniciar

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Simple-Sidebar", "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { /* arquivo corrompido: volta ao padrão */ }
        return new Settings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
