using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.AspNetCore.Components;
using Meziantou.AspNetCore.Components.Internals;
using Microsoft.AspNetCore.Components.Forms;

namespace Meziantou.AspNetCore.Components;

/// <summary>Represents a field in a generic form, providing metadata and rendering capabilities for a model property.</summary>
/// <typeparam name="TModel">The type of the model containing the field.</typeparam>
/// <remarks>
/// <para>
/// This class is used by the GenericForm component to automatically generate form fields based on model properties.
/// It reads metadata from attributes such as <see cref="DisplayAttribute"/>, <see cref="DisplayNameAttribute"/>,
/// <see cref="DescriptionAttribute"/>, and <see cref="EditorAttribute"/> to customize the field's appearance and behavior.
/// </para>
/// </remarks>
public sealed class GenericFormField<TModel>
{
    private static readonly MethodInfo EventCallbackFactoryCreate = GetEventCallbackFactoryCreate();
    private static readonly FieldMetadata[] EditableProperties = GetEditableProperties();

    // The editable properties sorted by display order. They are sorted on the first use rather than in the static
    // constructor, so that reading the attributes of a property never surfaces as a TypeInitializationException.
    private static FieldMetadata[]? s_orderedEditableProperties;

    private readonly GenericForm<TModel> _form;
    private readonly FieldMetadata _metadata;

    /// <summary>Occurs when the field value changes.</summary>
    public event EventHandler? ValueChanged;

    private GenericFormField(GenericForm<TModel> form, FieldMetadata metadata)
    {
        _form = form;
        _metadata = metadata;
    }

    /// <summary>Creates the fields of the form, sorted by <see cref="DisplayOrder"/>.</summary>
    internal static List<GenericFormField<TModel>> Create(GenericForm<TModel> form)
    {
        // The order comes from DisplayAttribute.Order, which is set where the attribute is declared and never changes,
        // so the fields are sorted once per model type instead of on every render. OrderBy is a stable sort.
        var properties = s_orderedEditableProperties ??= [.. EditableProperties.OrderBy(static property => GetDisplayOrder(property.DisplayAttribute))];
        var result = new List<GenericFormField<TModel>>(properties.Length);
        foreach (var prop in properties)
        {
            result.Add(new GenericFormField<TModel>(form, prop));
        }

        return result;
    }

    private static FieldMetadata[] GetEditableProperties()
    {
        var result = new List<FieldMetadata>();
        var properties = typeof(TModel).GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy);
        foreach (var prop in properties)
        {
            // Skip the properties the callers of the class cannot set: the value is written by reflection, which would
            // ignore the accessibility of the setter
            if (!HasPublicSetter(prop))
                continue;

            // Skip the indexers, as they have no value without arguments
            if (prop.GetIndexParameters().Length > 0)
                continue;

            if (prop.GetCustomAttribute<EditableAttribute>() is { } editor && !editor.AllowEdit)
                continue;

            result.Add(new FieldMetadata(prop));
        }

        return result.ToArray();
    }

    private static bool HasPublicSetter(PropertyInfo property)
    {
        var setter = property.GetSetMethod(nonPublic: false);
        if (setter is null)
            return false;

        // An init setter has a modifier on its return type. The type is compared by name, as an assembly can declare its own copy.
        return !setter.ReturnParameter.GetRequiredCustomModifiers().Any(static modifier => modifier.FullName == "System.Runtime.CompilerServices.IsExternalInit");
    }

    /// <summary>Gets the <see cref="PropertyInfo"/> representing the model property for this field.</summary>
    public PropertyInfo Property => _metadata.Property;

    /// <summary>Gets the HTML id attribute value for the editor element.</summary>
    public string EditorId => _form.BaseEditorId + '_' + Property.Name;

    /// <summary>Gets the model instance that owns this field.</summary>
    public TModel Owner => _form.Model!;

    /// <summary>Gets the display name for the field, determined from <see cref="DisplayAttribute"/> or <see cref="DisplayNameAttribute"/>, or the property name if no attribute is present.</summary>
    public string DisplayName
    {
        get
        {
            // The attributes are cached, but GetName and DisplayName are called on every access: they return a
            // localized value when the attribute has a resource type or overrides DisplayName.
            var displayAttribute = _metadata.DisplayAttribute;
            if (displayAttribute is not null)
            {
                var displayName = displayAttribute.GetName();
                if (!string.IsNullOrEmpty(displayName))
                    return displayName;
            }

            var displayNameAttribute = _metadata.DisplayNameAttribute;
            if (displayNameAttribute is not null)
            {
                var displayName = displayNameAttribute.DisplayName;
                if (!string.IsNullOrEmpty(displayName))
                    return displayName;
            }

            return Property.Name;
        }
    }

    /// <summary>Gets the display order for the field from the <see cref="DisplayAttribute"/>. Returns 10000 if not specified, as recommended by Microsoft.</summary>
    public int DisplayOrder => GetDisplayOrder(_metadata.DisplayAttribute);

    private static int GetDisplayOrder(DisplayAttribute? displayAttribute)
    {
        if (displayAttribute is not null)
        {
            var displayOrder = displayAttribute.GetOrder();
            if (displayOrder is not null)
                return (int)displayOrder;
        }

        // https://docs.microsoft.com/en-us/dotnet/api/system.componentmodel.dataannotations.displayattribute.getorder?view=net-5.0#remarks
        // If an order is not specified, presentation layers should consider setting the value
        // of the Order property to 10000. This value lets explicitly-ordered fields be displayed
        // before and after the fields that do not have a specified order.
        return 10_000;
    }

    /// <summary>Gets the description for the field from <see cref="DisplayAttribute"/> or <see cref="DescriptionAttribute"/>.</summary>
    public string? Description
    {
        get
        {
            var displayAttribute = _metadata.DisplayAttribute;
            if (displayAttribute is not null)
            {
                var description = displayAttribute.GetDescription();
                if (!string.IsNullOrEmpty(description))
                    return description;
            }

            var descriptionAttribute = _metadata.DescriptionAttribute;
            if (descriptionAttribute is not null)
            {
                var description = descriptionAttribute.Description;
                if (!string.IsNullOrEmpty(description))
                    return description;
            }

            return null;
        }
    }

    /// <summary>Gets the prompt text for the field from <see cref="DisplayAttribute"/>.</summary>
    public string? Prompt
    {
        get
        {
            var displayAttribute = _metadata.DisplayAttribute;
            if (displayAttribute is not null)
            {
                var prompt = displayAttribute.GetPrompt();
                if (!string.IsNullOrEmpty(prompt))
                    return prompt;
            }

            return null;
        }
    }

    /// <summary>Gets the property type.</summary>
    public Type PropertyType => Property.PropertyType;

    /// <summary>Gets or sets the current value of the field.</summary>
    public object? Value
    {
        get => Property.GetValue(Owner);
        set
        {
            if (Property.SetMethod != null && !Equals(Value, value))
            {
                Property.SetValue(Owner, value);
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Gets a render fragment that renders the appropriate input editor for this field.</summary>
    public RenderFragment EditorTemplate
    {
        get
        {
            if (field is not null)
                return field;

            var lambda = CreateValueExpression();

            // Create(object receiver, Action<object> callback
            var method = EventCallbackFactoryCreate.MakeGenericMethod(PropertyType);

            // value => Field.Value = value;
            var changeHandlerParameter = Expression.Parameter(PropertyType);
            var body = Expression.Assign(Expression.Property(Expression.Constant(this), nameof(Value)), Expression.Convert(changeHandlerParameter, typeof(object)));
            var changeHandlerLambda = Expression.Lambda(typeof(Action<>).MakeGenericType(PropertyType), body, changeHandlerParameter);
            var changeHandler = method.Invoke(EventCallback.Factory, [this, changeHandlerLambda.Compile()]);

            return field ??= builder =>
            {
                var (componentType, additonalAttributes) = _metadata.Editor;
                builder.OpenComponent(0, componentType);
                builder.AddAttribute(1, "Value", Value);
                builder.AddAttribute(2, "ValueChanged", changeHandler);
                builder.AddAttribute(3, "ValueExpression", lambda);
                builder.AddAttribute(4, "id", EditorId);
                builder.AddAttribute(5, "class", _form.EditorClass);
                builder.AddAttribute(6, "placeholder", Prompt);
                builder.AddMultipleAttributes(7, additonalAttributes);
                builder.CloseComponent();
            };
        }
    }

    // Creates the expression that identifies the field: Blazor gets the instance and the property to validate from it, and
    // the name of the input when the form is statically rendered
    private LambdaExpression CreateValueExpression()
    {
        // () => Model.Property, where Model is the expression given by @bind-Model: the name of the input is Model.Property
        if (_form.ModelExpression is { } modelExpression && CanFormatFieldName(modelExpression.Body))
        {
            var lambda = CreateLambda(modelExpression.Body);
            if (GetFieldIdentifier(lambda) is { } identifier && ReferenceEquals(identifier.Model, Owner))
                return lambda;
        }

        // () => Owner.Property: the name of the input is Property
        return CreateLambda(Expression.Constant(Owner, typeof(TModel)));

        LambdaExpression CreateLambda(Expression model)
            => Expression.Lambda(typeof(Func<>).MakeGenericType(PropertyType), Expression.Property(model, Property));
    }

    private static FieldIdentifier? GetFieldIdentifier(LambdaExpression lambda)
    {
        // FieldIdentifier.Create is generic over the type of the property, but only needs an expression that returns an object
        var accessor = Expression.Lambda<Func<object?>>(Expression.Convert(lambda.Body, typeof(object)));
        try
        {
            return FieldIdentifier.Create(accessor);
        }
        catch (ArgumentException)
        {
            // The expression does not return an instance, for instance because the parent already removed the model
            return null;
        }
    }

    // Blazor makes the name of an input from its expression, and throws when the expression contains a method call other
    // than an indexer, or an index it cannot evaluate. Any other expression only makes the name shorter.
    private static bool CanFormatFieldName(Expression? expression)
    {
        while (expression is not null)
        {
            switch (expression)
            {
                case MemberExpression member:
                    expression = member.Expression;
                    break;

                case BinaryExpression { NodeType: ExpressionType.ArrayIndex } arrayIndex:
                    if (!IsConstantOrCapturedVariable(arrayIndex.Right))
                        return false;

                    expression = arrayIndex.Left;
                    break;

                case MethodCallExpression { Method: { IsSpecialName: true, Name: "get_Item" }, Arguments: [var index] } indexer:
                    if (!IsConstantOrCapturedVariable(index))
                        return false;

                    expression = indexer.Object;
                    break;

                case MethodCallExpression:
                    return false;

                default:
                    return true;
            }
        }

        return true;

        static bool IsConstantOrCapturedVariable(Expression index) => index is ConstantExpression or MemberExpression { Expression: ConstantExpression };
    }

    /// <summary>Gets a render fragment that renders the validation message for this field, or <see langword="null"/> if field validation is disabled.</summary>
    public RenderFragment? FieldValidationTemplate
    {
        get
        {
            if (!_form.EnableFieldValidation)
                return null;

            return field ??= builder =>
            {
                // () => Owner.Property
                var access = Expression.Property(Expression.Constant(Owner, typeof(TModel)), Property);
                var lambda = Expression.Lambda(typeof(Func<>).MakeGenericType(PropertyType), access);

                builder.OpenComponent(0, typeof(ValidationMessage<>).MakeGenericType(PropertyType));
                builder.AddAttribute(1, "For", lambda);
                builder.CloseComponent();
            };
        }
    }

    private static (Type ComponentType, IEnumerable<KeyValuePair<string, object>>? AdditonalAttributes) GetEditorType(PropertyInfo property)
    {
        // Check EditorAttribute declared on the property
        var editorAttributes = property.GetCustomAttributes<EditorAttribute>();
        foreach (var editorAttribute in editorAttributes)
        {
            if (editorAttribute.EditorBaseTypeName == typeof(InputBase<>).AssemblyQualifiedName)
                return (Type.GetType(editorAttribute.EditorTypeName, throwOnError: true)!, null);
        }

        // Check EditorAttribute declared on the property type
        editorAttributes = property.PropertyType.GetCustomAttributes<EditorAttribute>();
        foreach (var editorAttribute in editorAttributes)
        {
            if (editorAttribute.EditorBaseTypeName == typeof(InputBase<>).AssemblyQualifiedName)
                return (Type.GetType(editorAttribute.EditorTypeName, throwOnError: true)!, null);
        }

        // Infer the editor based on the property type and other annotations
        if (property.PropertyType == typeof(bool))
            return (typeof(InputCheckbox), null);

        if (property.PropertyType == typeof(string))
        {
            var dataType = property.GetCustomAttribute<DataTypeAttribute>();
            if (dataType is not null)
            {
                if (dataType.DataType == DataType.Date)
                    return (typeof(InputText), new[] { KeyValuePair.Create<string, object>("type", "date") });

                if (dataType.DataType == DataType.DateTime)
                    return (typeof(InputText), new[] { KeyValuePair.Create<string, object>("type", "datetime-local") });

                if (dataType.DataType == DataType.EmailAddress)
                    return (typeof(InputText), new[] { KeyValuePair.Create<string, object>("type", "email") });

                if (dataType.DataType == DataType.MultilineText)
                    return (typeof(InputTextArea), null);

                if (dataType.DataType == DataType.Password)
                    return (typeof(InputText), new[] { KeyValuePair.Create<string, object>("type", "password") });

                if (dataType.DataType == DataType.PhoneNumber)
                    return (typeof(InputText), new[] { KeyValuePair.Create<string, object>("type", "tel") });

                if (dataType.DataType == DataType.Time)
                    return (typeof(InputText), new[] { KeyValuePair.Create<string, object>("type", "time") });

                if (dataType.DataType == DataType.Url)
                    return (typeof(InputText), new[] { KeyValuePair.Create<string, object>("type", "url") });
            }

            return (typeof(InputText), null);
        }

        var underlyingType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;

        if (underlyingType == typeof(short))
            return (typeof(InputNumber<>).MakeGenericType(property.PropertyType), null);

        if (underlyingType == typeof(int))
            return (typeof(InputNumber<>).MakeGenericType(property.PropertyType), null);

        if (underlyingType == typeof(long))
            return (typeof(InputNumber<>).MakeGenericType(property.PropertyType), null);

        if (underlyingType == typeof(float))
            return (typeof(InputNumber<>).MakeGenericType(property.PropertyType), null);

        if (underlyingType == typeof(double))
            return (typeof(InputNumber<>).MakeGenericType(property.PropertyType), null);

        if (underlyingType == typeof(decimal))
            return (typeof(InputNumber<>).MakeGenericType(property.PropertyType), null);

        if (underlyingType == typeof(DateTime))
        {
            var dataType = property.GetCustomAttribute<DataTypeAttribute>();
            if (dataType is not null && dataType.DataType == DataType.Date)
                return (typeof(InputDate<>).MakeGenericType(property.PropertyType), null);

            return (typeof(InputDateTime<>).MakeGenericType(property.PropertyType), null);
        }

        if (underlyingType == typeof(DateTimeOffset))
        {
            var dataType = property.GetCustomAttribute<DataTypeAttribute>();
            if (dataType is not null && dataType.DataType == DataType.Date)
                return (typeof(InputDate<>).MakeGenericType(property.PropertyType), null);

            return (typeof(InputDateTime<>).MakeGenericType(property.PropertyType), null);
        }

        if (underlyingType == typeof(Guid))
            return (typeof(InputGuid<>).MakeGenericType(property.PropertyType), null);

        if (property.PropertyType == typeof(Uri))
            return (typeof(InputUrl<Uri>), null);

        // Note underlyingType unwraps Nullable<T>, so nullable enums are handled here too
        if (underlyingType.IsEnum)
        {
            if (!underlyingType.IsDefined(typeof(FlagsAttribute), inherit: true))
                return (typeof(InputEnumSelect<>).MakeGenericType(property.PropertyType), null);
        }

        // No dedicated editor for this type. InputText cannot be used because it is an InputBase<string> while the
        // value, the change callback and the value expression are all built from the property type, so use a text
        // input that stays generic over the property type instead.
        return (typeof(InputTextFallback<>).MakeGenericType(property.PropertyType), null);
    }

    /// <summary>The attributes of an editable property and its editor, shared by every form of <typeparamref name="TModel"/>.</summary>
    /// <remarks>
    /// Each value is looked up on its first use. A lookup that throws is not cached, so it throws again on the next use,
    /// as it did when the attributes were read on every access. Two threads may look up the same value at the same time:
    /// they get equivalent results, and assigning a reference is atomic.
    /// </remarks>
    private sealed class FieldMetadata(PropertyInfo property)
    {
        // Marks an attribute that was looked up and is not declared on the property
        private static readonly object Missing = new();

        private object? _displayAttribute;
        private object? _displayNameAttribute;
        private object? _descriptionAttribute;
        private EditorDescriptor? _editor;

        public PropertyInfo Property { get; } = property;

        public DisplayAttribute? DisplayAttribute => GetAttribute<DisplayAttribute>(ref _displayAttribute);

        public DisplayNameAttribute? DisplayNameAttribute => GetAttribute<DisplayNameAttribute>(ref _displayNameAttribute);

        public DescriptionAttribute? DescriptionAttribute => GetAttribute<DescriptionAttribute>(ref _descriptionAttribute);

        public EditorDescriptor Editor => _editor ??= GetEditor();

        private EditorDescriptor GetEditor()
        {
            var (componentType, additionalAttributes) = GetEditorType(Property);
            return new EditorDescriptor(componentType, additionalAttributes);
        }

        private T? GetAttribute<T>(ref object? cache)
            where T : Attribute
        {
            var value = cache;
            if (value is null)
            {
                value = Property.GetCustomAttribute<T>() ?? Missing;
                cache = value;
            }

            return value as T;
        }
    }

    private sealed record EditorDescriptor(Type ComponentType, IEnumerable<KeyValuePair<string, object>>? AdditionalAttributes);

    private static MethodInfo GetEventCallbackFactoryCreate()
    {
        return typeof(EventCallbackFactory).GetMethods()
            .Single(m =>
            {
                if (m.Name != "Create" || !m.IsPublic || m.IsStatic || !m.IsGenericMethod)
                    return false;

                var generic = m.GetGenericArguments();
                if (generic.Length != 1)
                    return false;

                var args = m.GetParameters();
                return args.Length == 2 && args[0].ParameterType == typeof(object) && args[1].ParameterType.IsGenericType && args[1].ParameterType.GetGenericTypeDefinition() == typeof(Action<>);
            });
    }
}
