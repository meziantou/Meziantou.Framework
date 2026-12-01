using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// Adds the optional content properties of a document (<c>/OCProperties</c>, ISO 32000-2, 8.11.4) to those of another
/// document its pages are imported into: the groups, their state in the default configuration, and the other
/// configurations.
/// </summary>
internal static class OptionalContentImporter
{
    private static readonly PdfName OCPropertiesName = PdfName.Create("OCProperties");
    private static readonly PdfName OCGsName = PdfName.Create("OCGs");
    private static readonly PdfName ConfigsName = PdfName.Create("Configs");
    private static readonly PdfName BaseStateName = PdfName.Create("BaseState");
    private static readonly PdfName UnchangedName = PdfName.Create("Unchanged");
    private static readonly PdfName OnName = PdfName.Create("ON");
    private static readonly PdfName OffName = PdfName.Create("OFF");

    // The entries of the default configuration whose items are added to those of the target
    private static readonly PdfName[] ListNames = [PdfName.Create("Order"), PdfName.Create("AS"), PdfName.Create("RBGroups"), PdfName.Create("Locked")];

    /// <summary>Gets a value indicating whether one of the groups of a document is among the objects copied.</summary>
    public static bool IsUsed(PdfDocument source, Dictionary<PdfReference, PdfReference> copied)
    {
        if (source.Catalog.Get<PdfDictionary>(OCPropertiesName)?.Get<PdfArray>(OCGsName) is not { } groups)
            return false;

        foreach (var item in groups)
        {
            if (item is PdfReference reference && copied.ContainsKey(reference))
                return true;
        }

        return false;
    }

    public static void Import(PdfDocument source, PdfDocument target, PdfObjectImporter importer)
    {
        if (source.Catalog.Get<PdfDictionary>(OCPropertiesName) is not { } sourceProperties)
            return;

        if (target.Catalog.Get<PdfDictionary>(OCPropertiesName) is not { } properties)
        {
            target.Catalog[OCPropertiesName] = importer.Copy(sourceProperties);
            return;
        }

        var sourceGroups = new List<PdfReference>();
        foreach (var item in sourceProperties.Get<PdfArray>(OCGsName) ?? [])
        {
            if (item is PdfReference reference && reference.Resolve() is PdfDictionary)
            {
                sourceGroups.Add(reference);
            }
        }

        var groups = GetOrAddArray(properties, OCGsName);
        foreach (var group in sourceGroups)
        {
            groups.Add(importer.Copy(group));
        }

        if (properties.Get<PdfDictionary>(PdfNames.D) is not { } configuration)
        {
            configuration = new PdfDictionary();
            properties[PdfNames.D] = configuration;
        }

        var sourceConfiguration = sourceProperties.Get<PdfDictionary>(PdfNames.D) ?? new PdfDictionary();
        SetStates(sourceGroups, sourceConfiguration, configuration, importer);
        foreach (var name in ListNames)
        {
            if (sourceConfiguration.Get<PdfArray>(name) is { Count: > 0 } items)
            {
                var list = GetOrAddArray(configuration, name);
                foreach (var item in items)
                {
                    list.Add(importer.Copy(item));
                }
            }
        }

        // The alternate configurations change the groups of their document only
        foreach (var item in sourceProperties.Get<PdfArray>(ConfigsName) ?? [])
        {
            if (PdfReference.ResolveIfReference(item) is PdfDictionary alternate && importer.Copy(alternate) is PdfDictionary copy)
            {
                if (copy.GetName(BaseStateName) != UnchangedName)
                {
                    copy[BaseStateName] = UnchangedName;
                    copy.Remove(OnName);
                    copy.Remove(OffName);
                    SetStates(sourceGroups, alternate, copy, importer);
                }

                GetOrAddArray(properties, ConfigsName).Add(copy);
            }
        }
    }

    /// <summary>Lists groups as they are in a configuration in another one, in which the other groups stay as they are.</summary>
    private static void SetStates(List<PdfReference> groups, PdfDictionary source, PdfDictionary target, PdfObjectImporter importer)
    {
        var on = ReadGroups(source.Get<PdfArray>(OnName));
        var off = ReadGroups(source.Get<PdfArray>(OffName));
        var isOnByDefault = source.GetName(BaseStateName)?.Value != "OFF";
        foreach (var group in groups)
        {
            // The /OFF array is applied after the /ON array
            var dictionary = group.Resolve();
            var isOn = !off.Contains(dictionary) && (isOnByDefault || on.Contains(dictionary));
            GetOrAddArray(target, isOn ? OnName : OffName).Add(importer.Copy(group));
        }
    }

    private static HashSet<PdfObject> ReadGroups(PdfArray? array) => new((array ?? []).Select(PdfReference.ResolveIfReference), ReferenceEqualityComparer.Instance);

    private static PdfArray GetOrAddArray(PdfDictionary dictionary, PdfName name)
    {
        if (dictionary.Get<PdfArray>(name) is { } array)
            return array;

        array = [];
        dictionary[name] = array;
        return array;
    }
}
