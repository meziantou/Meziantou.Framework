using Meziantou.Framework.Annotations;

namespace Meziantou.Framework.StronglyTypedId.FuzzIds;

/// <summary>A class, which can be null, with the text of its value as its text.</summary>
[StronglyTypedId<string>(GenerateToStringAsRecord = false)]
public sealed partial class ClassStringId;
