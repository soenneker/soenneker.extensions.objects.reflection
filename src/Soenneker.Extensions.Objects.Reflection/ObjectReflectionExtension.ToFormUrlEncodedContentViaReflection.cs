using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Net.Http;
using System.Reflection;
using System.Text.Json.Serialization;

namespace Soenneker.Extensions.Objects.Reflection;

/// <summary>
/// Represents the object extension.
/// </summary>
public static partial class ObjectReflectionExtension
{
    private static readonly ConcurrentDictionary<Type, (PropertyInfo[] Props, string[] Names)> _formUrlEncodedPropCache = new();

    /// <summary>
    /// Converts an object into FormUrlEncodedContent using reflection,
    /// honoring JsonPropertyName attributes on properties.
    /// Only top-level, readable instance properties are included.
    /// </summary>
    /// <returns>Converts an object into FormUrlEncodedContent using reflection, honoring JsonPropertyName attributes on properties. Only top-level, readable instance properties are included.</returns>
    [RequiresUnreferencedCode("Inspects properties of runtime types that cannot be statically analyzed. Preserve the reflected properties when trimming.")]
    public static FormUrlEncodedContent ToFormUrlEncodedContentViaReflection(this object obj)
    {
        if (obj is null)
            throw new ArgumentNullException(nameof(obj));

        Type type = obj.GetType();

        // Cache properties and names
        (PropertyInfo[] props, string[] names) = _formUrlEncodedPropCache.GetOrAdd(type, static t =>
        {
            PropertyInfo[] propsArray = GetReadablePublicProperties(t);
            var nameArr = new string[propsArray.Length];
            for (int i = 0; i < propsArray.Length; i++)
            {
                PropertyInfo prop = propsArray[i];
                nameArr[i] = prop.GetCustomAttribute<JsonPropertyNameAttribute>(false)?.Name ?? prop.Name;
            }

            return (propsArray, nameArr);
        });

        var list = new List<KeyValuePair<string, string>>(props.Length);

        for (var i = 0; i < props.Length; i++)
        {
            object? value = props[i].GetValue(obj);
            if (value is null)
                continue;

            string stringValue = ConvertToString(value);
            list.Add(new KeyValuePair<string, string>(names[i], stringValue));
        }

        return new FormUrlEncodedContent(list);
    }

    private static string ConvertToString(object value)
    {
        return value switch
        {
            string s => s,
            bool b => b ? "true" : "false",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };
    }
}
