using System.Xml;
using System.Xml.Linq;
using DVModManager.Models;

namespace DVModManager.Helpers;

/// <summary>
/// Reads and writes the per-server host settings choice that DVModProfiles keeps in its own
/// Settings.xml (<c>hostProfilePreferences</c>). DVModProfiles keys a server by its name in the
/// server browser, which is the lobby list's server name.
/// </summary>
/// <remarks>
/// The game rewrites this file from memory when it saves its mod settings, so write it only
/// while the game is closed.
/// </remarks>
public static class HostSettingsPreferences
{
    private const string ListElement = "hostProfilePreferences";
    private const string EntryElement = "HostProfilePreference";

    // DVModProfiles keeps the copy a "once" choice syncs under this folder when it stores
    // locally; a copy in the Steam Cloud is out of reach.
    private const string CopyFolder = "multiplayer";

    /// <summary>The server's choice, or null when DVModProfiles asks on join or has no entry.</summary>
    public static HostSettingsSync? Read(string modFolder, string server)
    {
        var doc = Load(SettingsPath(modFolder));
        var choice = doc == null ? null : FindEntry(doc, server)?.Element("Choice")?.Value;
        return Enum.TryParse<HostSettingsSync>(choice, ignoreCase: false, out var parsed)
               && Enum.IsDefined(parsed)
            ? parsed
            : null;
    }

    /// <summary>Sets the server's choice, keeping everything else in the file as it is.</summary>
    public static void Write(string modFolder, string server, string label, HostSettingsSync choice)
    {
        var path = SettingsPath(modFolder);
        var doc = Load(path) ?? new XDocument(new XElement("Settings"));
        var root = doc.Root!;

        var list = root.Element(ListElement);
        if (list == null)
        {
            list = new XElement(ListElement);
            root.Add(list);
        }

        var entry = FindEntry(doc, server);
        var previous = entry?.Element("Choice")?.Value;
        if (entry == null)
        {
            entry = new XElement(EntryElement, new XElement("Server", server));
            list.Add(entry);
        }
        entry.SetElementValue("Label", label);
        entry.SetElementValue("Choice", choice.ToString());

        // Same rule as DVModProfiles: a fresh "once" choice syncs again on the next join.
        if (!(previous == nameof(HostSettingsSync.Once) && choice == HostSettingsSync.Once))
            DeleteCopy(modFolder, server);

        using var writer = XmlWriter.Create(path, new XmlWriterSettings { Indent = true });
        doc.Save(writer);
    }

    private static string SettingsPath(string modFolder) => Path.Combine(modFolder, ModLocalFiles.SettingsFileName);

    private static XDocument? Load(string path)
    {
        if (!File.Exists(path)) return null;
        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        return XDocument.Load(reader);
    }

    private static XElement? FindEntry(XDocument doc, string server) =>
        doc.Root?.Element(ListElement)?.Elements(EntryElement)
            .FirstOrDefault(e => string.Equals(e.Element("Server")?.Value, server, StringComparison.Ordinal));

    private static void DeleteCopy(string modFolder, string server)
    {
        var name = Path.GetInvalidFileNameChars().Aggregate(server, (s, c) => s.Replace(c, '_'));
        var copy = Path.Combine(modFolder, CopyFolder, name + ".json");
        if (File.Exists(copy)) File.Delete(copy);
    }
}
