using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Exceptions;
using IdentityServerNET.Models.Extensions;
using IdentityServerNET.Models.IdentityServerWrappers;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace IdentityServer.Areas.Admin.Pages.Resources.EditApi;

public class CollectionsModel : EditApiResourcePageModel
{
    public CollectionsModel(IResourceDbContext resourceDbContext)
        : base(resourceDbContext)
    {
    }

    async public Task<IActionResult> OnGetAsync(string id)
    {
        await LoadCurrentApiResourceAsync(id);

        this.Input = new InputModel()
        {
            ApiName = this.CurrentApiResource.Name
        };

        return Page();
    }

    async public Task<IActionResult> OnPostAsync()
    {
        return await SecureHandlerAsync(async () =>
        {
            await LoadCurrentApiResourceAsync(Input.ApiName);

            string[] values = Input.PropertyValue == null ?
                                new string[0] :
                                Input.PropertyValue
                                    .Replace("\r", "")
                                    .Split('\n')
                                    .Select(v => v.Trim())
                                    .Where(v => !String.IsNullOrEmpty(v))
                                    .ToArray();

            // Only the string collections offered on this page may be written: without this check any
            // property name could be posted (e.g. AllowedScopes/AllowedGrantTypes, which have their own,
            // realm-aware pages) and bypass those pages' checks.
            var propertyInfo = GetEditableCollectionProperty(Input.PropertyName);
            if (propertyInfo == null)
            {
                throw new StatusMessageException("Invalid property");
            }

            var validationError = CollectionValueValidation.Validate(propertyInfo.Name, values);
            if (validationError != null)
            {
                throw new StatusMessageException(validationError);
            }

            propertyInfo.SetValue(this.CurrentApiResource, values);
            await _resourceDb.UpdateApiResourceAsync(this.CurrentApiResource, new[] { propertyInfo.Name });
        }
        , onFinally: () => RedirectToPage(new { id = Input.ApiName })
        , successMessage: $"{Input.PropertyName} successfully updated");
    }

    /// <summary>
    /// The string-collection properties of <see cref="ApiResourceModel"/> editable on this page
    /// (the same set the view renders).
    /// </summary>
    static public bool IsEditableCollectionProperty(PropertyInfo field)
        => field != null &&
           !InputModel.IgnoredProperties.Contains(field.Name) &&
           field.CanWrite && field.CanRead &&
           (field.PropertyType == typeof(string[]) ||
            field.PropertyType == typeof(ICollection<string>) ||
            field.PropertyType == typeof(IEnumerable<string>));

    static public PropertyInfo GetEditableCollectionProperty(string propertyName)
    {
        if (String.IsNullOrEmpty(propertyName))
        {
            return null;
        }

        var propertyInfo = typeof(ApiResourceModel).GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        return IsEditableCollectionProperty(propertyInfo) ? propertyInfo : null;
    }

    [BindProperty]
    public InputModel Input { get; set; }

    public class InputModel
    {
        public string ApiName { get; set; }
        public string PropertyName { get; set; }
        public string PropertyValue { get; set; }
        public string[] IgnoreProperties => IgnoredProperties;
        static internal readonly string[] IgnoredProperties = new string[0];
    }
}
