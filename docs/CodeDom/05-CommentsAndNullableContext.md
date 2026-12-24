---
title: Comments and nullable context
description: Add XML documentation, line comments and nullable annotations to the generated code.
---

## XML documentation

Types and members have `XmlComments`. [AddSummary](cref:Meziantou.Framework.CodeDom.XmlCommentCollection.AddSummary), [AddParam](cref:Meziantou.Framework.CodeDom.XmlCommentCollection.AddParam), [AddTypeParam](cref:Meziantou.Framework.CodeDom.XmlCommentCollection.AddTypeParam) and [AddReturn](cref:Meziantou.Framework.CodeDom.XmlCommentCollection.AddReturn) add the common elements, and `Add(XElement)` any other element. Statements have `CommentsBefore` and `CommentsAfter`, which write line comments:

<!-- ref:../../tests/Meziantou.Framework.CodeDom.Tests/CSharpCodeGeneratorTests.cs;region=CodeDom_Comments;format=md-fenced-code-block;dedent=true -->
```csharp
var method = new MethodDeclaration("Greet")
{
    Modifiers = Modifiers.Public,
    ReturnType = typeof(string),
};
var name = method.AddArgument("name", typeof(string));
method.XmlComments.AddSummary("Creates a greeting message.");
method.XmlComments.AddParam("name", "The name of the person to greet.");

var statement = new ReturnStatement(Expression.Add("Hello ", name));
statement.CommentsBefore.Add("Keep the message short");
method.Statements = statement;
```
<!-- endref -->

The method is written as:

<!-- ref:../../tests/Meziantou.Framework.CodeDom.Tests/CSharpCodeGeneratorTests.cs;region=CodeDom_CommentsOutput;format=md-fenced-code-block;dedent=true -->
```csharp
/// <summary>Creates a greeting message.</summary>
/// <param name="name">The name of the person to greet.</param>
public string Greet(string name)
{
    // Keep the message short
    return ("Hello " + name);
}
```
<!-- endref -->

A [CommentStatement](cref:Meziantou.Framework.CodeDom.CommentStatement) is a comment on its own line among the statements. Expressions, declarations and other code objects have `CommentsBefore` and `CommentsAfter` too. The comments of an expression are inline comments (`/* ... */`) by default; `Add(text, CommentType)` chooses the kind of each comment.

The text of a comment can come from anywhere: the generator keeps it inside the comment. A line comment and the XML documentation start each line of the text with `//` or `///`, and a line ends at every line terminator of C#: CR, LF, CRLF, and also U+0085 (next line), U+2028 (line separator) and U+2029 (paragraph separator), which end a comment for the compiler although few editors show them as line breaks. An inline comment whose text contains `*/` is written as a line comment.

## Nullable reference types

Set [NullableContext](cref:Meziantou.Framework.CodeDom.NullableContext) on a compilation unit, a type, a member or a statement to write a `#nullable` directive, and use [MakeNullable()](cref:Meziantou.Framework.CodeDom.TypeReference.MakeNullable) to annotate a reference type:

<!-- ref:../../tests/Meziantou.Framework.CodeDom.Tests/CSharpCodeGeneratorTests.cs;region=CodeDom_NullableContext;format=md-fenced-code-block;dedent=true -->
```csharp
var unit = new CompilationUnit
{
    NullableContext = NullableContext.Enable,
};
var type = unit.AddNamespace("Demo").AddType(new ClassDeclaration("Person"));
type.AddMember(new FieldDeclaration("_nickname", new TypeReference(typeof(string)).MakeNullable()));

Assert.Equal("""
    #nullable enable
    namespace Demo
    {
        class Person
        {
            string? _nickname;
        }
    }

    """, unit.ToCsharpString());
```
<!-- endref -->

[NullableContext.Enable](cref:Meziantou.Framework.CodeDom.NullableContext.Enable) writes `#nullable enable` and [Disable](cref:Meziantou.Framework.CodeDom.NullableContext.Disable) writes `#nullable disable`. [Default](cref:Meziantou.Framework.CodeDom.NullableContext.Default) writes nothing. The setting applies to the object only. After the object, the generator writes the directive of the closest enclosing object that has a setting, or `#nullable restore`, which goes back to the context of the project, when there is none. An object with the same setting as the enclosing one writes nothing.
