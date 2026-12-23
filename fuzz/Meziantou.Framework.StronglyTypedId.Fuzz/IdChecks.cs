namespace Meziantou.Framework.StronglyTypedId.Fuzz;

/// <summary>The properties to check on an ID, whatever its underlying type is.</summary>
internal abstract class IdChecks
{
    public abstract string Name { get; }

    public abstract void Parse(string text);

    public abstract void SystemTextJson(string json);

    public abstract void NewtonsoftJson(string json);

    public abstract void Yaml(string yaml);

    public abstract void Toml(string toml);
}
