namespace Meziantou.Framework.Assertions.Architecture.Reading;

// The member a piece of code belongs to, and the accessor when it is the code of an accessor of a property or an event.
// The default value is for the code that belongs to the type, not to one of its members.
internal readonly record struct CodeOwner(MemberElement? Member, MethodElement? Accessor);
