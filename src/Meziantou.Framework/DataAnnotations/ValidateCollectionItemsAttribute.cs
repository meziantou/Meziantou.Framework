using System.Collections;
using System.ComponentModel.DataAnnotations;

namespace Meziantou.Framework.DataAnnotations;

/// <summary>Validates each item in a collection by running validation on each item.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.Tests/DataAnnotations/ValidateCollectionItemsAttributeTests.cs" ref:region="ValidateCollectionItemsAttribute_Usage" ref:dedent="true">
/// public sealed class MyModel
/// {
///     // Validates each item using the data annotations of ChildModel
///     [ValidateCollectionItems]
///     public List&lt;ChildModel&gt;? Items { get; set; }
/// }
///
/// public sealed class ChildModel
/// {
///     [Required]
///     public string? Name { get; set; }
/// }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Property)]
[RequiresUnreferencedCode("The Type of instance cannot be statically discovered and the Type's properties can be trimmed.")]
public sealed class ValidateCollectionItemsAttribute : ValidationAttribute
{
    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        if (value is not IEnumerable enumerable)
            return ValidationResult.Success;

        var collectionName = validationContext.MemberName;
        List<ValidationResult>? errors = null;
        ValidationResult? firstError = null;
        var index = 0;
        foreach (var item in enumerable)
        {
            if (item is not null)
            {
                var itemResults = new List<ValidationResult>();
                var itemValidationContext = new ValidationContext(item, validationContext, validationContext.Items);
                if (!Validator.TryValidateObject(item, itemValidationContext, itemResults, validateAllProperties: true))
                {
                    var itemPath = collectionName + "[" + index.ToString(CultureInfo.InvariantCulture) + "]";
                    foreach (var itemResult in itemResults)
                    {
                        errors ??= [];
                        firstError ??= AddItemPath(itemPath, itemResult);

                        // The errors of a nested collection already contain the errors of the collections it contains
                        if (itemResult is CollectionItemsValidationResult collectionResult)
                        {
                            errors.AddRange(collectionResult.Errors.Select(error => AddItemPath(itemPath, error)));
                        }
                        else
                        {
                            errors.Add(AddItemPath(itemPath, itemResult));
                        }
                    }
                }
            }

            index++;
        }

        if (errors is null || firstError is null)
            return ValidationResult.Success;

        var message = ErrorMessage is null && ErrorMessageResourceName is null
            ? firstError.ErrorMessage
            : FormatErrorMessage(validationContext.DisplayName);

        var resultMemberNames = ErrorMessage is null && ErrorMessageResourceName is null
            ? firstError.MemberNames
            : errors.SelectMany(error => error.MemberNames).Distinct(StringComparer.Ordinal);

        return new CollectionItemsValidationResult(message, resultMemberNames, errors);
    }

    private static ValidationResult AddItemPath(string itemPath, ValidationResult result)
    {
        var memberNames = result.MemberNames.Any()
            ? result.MemberNames.Select(name => itemPath + "." + name).ToArray()
            : [itemPath];

        return new ValidationResult(result.ErrorMessage, memberNames);
    }

    public override bool IsValid(object? value)
    {
        if (value is null)
            return true;

        return IsValid(value, new ValidationContext(value)) == ValidationResult.Success;
    }
}
