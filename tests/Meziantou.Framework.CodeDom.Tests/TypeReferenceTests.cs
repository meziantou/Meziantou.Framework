namespace Meziantou.Framework.CodeDom.Tests;

public class TypeReferenceTests
{
    [Theory]
    [InlineData(typeof(int), "System.Int32")]
    [InlineData(typeof(int[]), "System.Int32[]")]
    [InlineData(typeof(int[,]), "System.Int32[,]")]
    [InlineData(typeof(IList<int[,]>), "System.Collections.Generic.IList<System.Int32[,]>")]
    [InlineData(typeof(int?), "System.Nullable<System.Int32>")]
    [InlineData(typeof(Uri), "System.Uri")]
    [InlineData(typeof(TestNested), "Meziantou.Framework.CodeDom.Tests.TypeReferenceTests+TestNested")]
    [InlineData(typeof(TestNested.TestNested2), "Meziantou.Framework.CodeDom.Tests.TypeReferenceTests+TestNested+TestNested2")]
    [InlineData(typeof(int[][]), "System.Int32[][]")]
    [InlineData(typeof(int[,][]), "System.Int32[][,]")]
    [InlineData(typeof(List<int>[]), "System.Collections.Generic.List<System.Int32>[]")]
    [InlineData(typeof(List<>), "System.Collections.Generic.List")]
    [InlineData(typeof(Dictionary<string, int>.Enumerator), "System.Collections.Generic.Dictionary<System.String, System.Int32>+Enumerator")]
    [InlineData(typeof(TypeWithoutNamespace.Inner), "TypeWithoutNamespace+Inner")]
    public void TypeReference_FromType(Type type, string expectedClrFullTypeName)
    {
        var typeReference = new TypeReference(type);
        Assert.Equal(expectedClrFullTypeName, typeReference.ClrFullTypeName);

        if (type.IsArray)
        {
            Assert.Equal(type.GetArrayRank(), typeReference.ArrayRank);
        }
        else
        {
            Assert.Equal(0, typeReference.ArrayRank);
        }
    }

    [Fact]
    public void TypeReference_FromGenericType()
    {
        // Act
        var typeReference = new TypeReference(typeof(Nullable<>)).MakeGeneric(typeof(int));
        Assert.Equal("System.Nullable<System.Int32>", typeReference.ClrFullTypeName);
        Assert.Equal([typeof(int).FullName], typeReference.Parameters.Select(p => p.ClrFullTypeName));
    }

    [Fact]
    public void Documentation_TypeReferenceArrays()
    {
        #region TypeReference_Arrays
        var nullableArray = new TypeReference(typeof(string)).MakeArray(1).MakeNullable();
        var arrayOfNullable = new TypeReference(typeof(string)).MakeNullable().MakeArray(1);
        var arrayOfArrays = new TypeReference(typeof(string[])).MakeArray(2);

        Assert.Equal("string[]? a;\n", new FieldDeclaration("a", nullableArray).ToCsharpString());
        Assert.Equal("string?[] b;\n", new FieldDeclaration("b", arrayOfNullable).ToCsharpString());
        Assert.Equal("string[,][] c;\n", new FieldDeclaration("c", arrayOfArrays).ToCsharpString());
        #endregion
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Clone_KeepsTheTypeArguments(bool useDeclaration)
    {
        var declaration = new ClassDeclaration("G") { Parameters = { new TypeParameter("T") } };
        var reference = useDeclaration ? new TypeReference(declaration) : new TypeReference(typeof(List<>));
        var name = reference.TypeName!;
        var type = reference.MakeGeneric(typeof(int));

        Assert.Equal(name + "<System.Int32>", type.ClrFullTypeName);
        Assert.Equal(name + "<System.Int32>[]", type.MakeArray(1).ClrFullTypeName);
        Assert.Equal(name + "<System.Int32>", type.MakeNullable().ClrFullTypeName);
        Assert.Equal(name + "<System.Int32>", type.Clone().ClrFullTypeName);

        var clone = type.Clone();
        clone.Parameters[0] = typeof(string);
        clone.Nullable = NullableAnnotation.Nullable;
        clone.ArrayRank = 2;
        Assert.Equal(name + "<System.String>[,]", clone.ClrFullTypeName);
        Assert.Equal(name + "<System.Int32>", type.ClrFullTypeName);
        Assert.Equal(NullableAnnotation.NotSet, type.Nullable);
        Assert.False(type.IsArray);
    }

    [Fact]
    public void DeclarationReference_FollowsTheDeclaration()
    {
        var declaration = new ClassDeclaration("G");
        var type = new TypeReference(declaration);
        Assert.Equal("G", type.ClrFullTypeName);

        declaration.Parameters.Add(new TypeParameter("T"));
        Assert.Equal("G<T>", type.ClrFullTypeName);
        Assert.Equal("G<T>[]", type.MakeArray(1).ClrFullTypeName);
        Assert.Equal(["T"], type.Parameters.Select(parameter => parameter.ClrFullTypeName));
    }

    [Fact]
    public void ArrayRank_IsTheOuterArray()
    {
        var type = new TypeReference(typeof(int[,][]));
        Assert.Equal(2, type.ArrayRank);

        type.ArrayRank = 3;
        Assert.Equal("System.Int32[][,,]", type.ClrFullTypeName);

        type.ArrayRank = 0;
        Assert.Equal("System.Int32[]", type.ClrFullTypeName);
        Assert.True(type.IsArray);

        type.ArrayRank = 0;
        Assert.Equal("System.Int32", type.ClrFullTypeName);
        Assert.False(type.IsArray);

        type.ArrayRank = 0;
        type.ArrayRank = 1;
        Assert.Equal("System.Int32[]", type.ClrFullTypeName);
        Assert.Throws<ArgumentOutOfRangeException>(() => type.ArrayRank = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => type.MakeArray(0));
    }

    [Fact]
    public void Documentation_TypeReference()
    {
        #region TypeReference_Example
        var stringType = new TypeReference(typeof(string));
        var listOfInt = new TypeReference(typeof(List<>)).MakeGeneric(new TypeReference(typeof(int)));
        var intArray = new TypeReference(typeof(int)).MakeArray(1);

        Assert.Equal("System.String", stringType.ClrFullTypeName);
        Assert.Equal("System.Collections.Generic.List<System.Int32>", listOfInt.ClrFullTypeName);
        Assert.Equal("System.Int32[]", intArray.ClrFullTypeName);
        #endregion
    }

    private sealed class TestNested
    {
        public sealed class TestNested2
        {
        }
    }
}
