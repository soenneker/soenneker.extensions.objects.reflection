using Microsoft.Extensions.Logging;
using Soenneker.Extensions.Enumerable.String;
using Soenneker.Extensions.String;
using Soenneker.Utils.Json;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.Contracts;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using Soenneker.Utils.PooledStringBuilders;

namespace Soenneker.Extensions.Objects.Reflection;

/// <summary>
/// Reflection-based object extension methods
/// </summary>
public static partial class ObjectReflectionExtension
{
    private static readonly ConcurrentDictionary<Type, (PropertyInfo[] Props, string[] Names)> _declaredPropCache = new();
    private static readonly ConcurrentDictionary<Type, (PropertyInfo Property, string Name, string LowerName)[]> _queryNames = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> _publicPropCache = new();
    private static readonly ConcurrentDictionary<Type, QueryWriter[]> _queryPropertyCache = new();

    private delegate void QueryWriter(object instance, ref PooledStringBuilder builder);

    /// <summary>
    /// Converts an object's public instance properties into a dictionary.
    /// Uses <see cref="JsonPropertyNameAttribute"/> if present for the key.
    /// Only declared properties (not inherited) are included.
    /// Optimized for low allocations and high performance.
    /// </summary>
    /// <param name="source">The object to convert.</param>
    /// <returns>A dictionary of property names (or JSON names) to values.</returns>
    [Pure]
    [RequiresUnreferencedCode("Inspects properties of runtime types that cannot be statically analyzed. Preserve the reflected properties when trimming.")]
    public static Dictionary<string, object?> ToDictionaryViaReflection(this object? source)
    {
        if (source is null)
            return new Dictionary<string, object?>();

        Type type = source.GetType();

        (PropertyInfo[] props, string[] names) = GetDeclaredProperties(type);

        var dict = new Dictionary<string, object?>(props.Length);

        for (var i = 0; i < props.Length; i++)
        {
            dict[names[i]] = props[i]
                .GetValue(source);
        }

        return dict;
    }

    /// <summary>
    /// Uses Reflection to build a query string out of an object. If object is null, returns an empty string. Uses the object's property names as the keys of the query string.
    /// </summary>
    /// <remarks>This string's first character is a question mark (unless the object is null, then it's null)</remarks>
    /// <returns>Uses Reflection to build a query string out of an object. If object is null, returns an empty string. Uses the object's property names as the keys of the query string.</returns>
    [Pure]
    [RequiresUnreferencedCode("Inspects properties of runtime types that cannot be statically analyzed. Preserve the reflected properties when trimming.")]
    public static string ToQueryStringViaReflection(this object? obj, bool loweredPropertyNames = true)
    {
        if (obj is null)
            return string.Empty;

        Type type = obj.GetType();
        var props = _queryNames.GetOrAdd(type, static t =>
        {
            PropertyInfo[] properties = GetReadablePublicProperties(t);
            var names = new (PropertyInfo, string, string)[properties.Length];
            for (int i = 0; i < properties.Length; i++)
            {
                string name = properties[i].Name.ToEscaped();
                names[i] = (properties[i], name, name.ToLowerInvariantFast());
            }
            return names;
        });

        var builder = new PooledStringBuilder(stackalloc char[256]);
        try
        {
            foreach (ref readonly var property in props.AsSpan())
            {
                object? val = property.Property.GetValue(obj);
                if (val is null)
                    continue;

                builder.Append(builder.Length == 0 ? '?' : '&');
                builder.Append(loweredPropertyNames ? property.LowerName : property.Name);
                builder.Append('=');
                if (val.ToString() is string text)
                    AppendEscaped(ref builder, text);
            }

            return builder.ToString();
        }
        finally
        {
            builder.Dispose();
        }
    }

    /// <summary>
    /// Builds a query string from cached property accessors. <para/>
    /// Uses the object's property name OR 'JsonPropertyName' attribute as the keys of the query string. Escapes the value. <para/>
    /// Uses JSON-compatible property names and scalar formatting without serializing the containing object. <para/>
    /// </summary>
    /// <remarks>This string's first character is a question mark (unless the object is null, then it's null)</remarks>
    /// <returns>If object is null, returns an empty string.</returns>
    [Pure]
    [RequiresUnreferencedCode("Inspects properties of runtime types that cannot be statically analyzed. Preserve the reflected properties when trimming.")]
    [RequiresDynamicCode("Serializing query values of runtime types may require runtime code generation.")]
    public static string ToQueryStringViaCachedReflection(this object? obj)
    {
        if (obj is null)
            return "";

        QueryWriter[] properties = _queryPropertyCache.GetOrAdd(obj.GetType(), static type => CreateQueryProperties(type));
        var builder = new PooledStringBuilder(stackalloc char[256]);
        try
        {
            foreach (QueryWriter write in properties)
                write(obj, ref builder);

            return builder.ToString();
        }
        finally
        {
            builder.Dispose();
        }
    }

    private static readonly System.Buffers.SearchValues<char> _unreserved =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._~");

    private static void AppendEscaped(ref PooledStringBuilder builder, string text)
    {
        if (!text.AsSpan().ContainsAnyExcept(_unreserved))
        {
            builder.Append(text);
            return;
        }

        if (text.Length <= 4096)
        {
            // Each UTF-8 byte needs at most three characters when percent-encoded.
            int capacity = System.Text.Encoding.UTF8.GetByteCount(text) * 3;
            if (Uri.TryEscapeDataString(text, builder.AppendSpan(capacity), out int written))
            {
                builder.Shrink(capacity - written);
                return;
            }

            builder.Shrink(capacity);
        }

        builder.Append(text.ToEscaped());
    }

    [RequiresUnreferencedCode("Inspects properties of runtime types that cannot be statically analyzed. Preserve the reflected properties when trimming.")]
    [RequiresDynamicCode("Serializing query values of runtime types may require runtime code generation.")]
    private static QueryWriter[] CreateQueryProperties(Type type)
    {
        PropertyInfo[] properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public);
        var result = new List<QueryWriter>(properties.Length);

        foreach (PropertyInfo property in properties)
        {
            if (!property.CanRead || property.GetIndexParameters().Length != 0)
                continue;

            JsonIgnoreCondition ignoreCondition = property.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition ?? JsonIgnoreCondition.WhenWritingNull;
            if (ignoreCondition == JsonIgnoreCondition.Always)
                continue;

            string name = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            ParameterExpression instance = Expression.Parameter(typeof(object), "instance");
            UnaryExpression converted = Expression.Convert(instance, type);
            MemberExpression access = Expression.Property(converted, property);
            Type scalar = Nullable.GetUnderlyingType(access.Type) ?? access.Type;
            string key = name.ToEscaped() + "=";
            QueryWriter writer = scalar == typeof(int) ? CreateScalarWriter<int>(key, access, instance, ignoreCondition)
                : scalar == typeof(long) ? CreateScalarWriter<long>(key, access, instance, ignoreCondition)
                : scalar == typeof(Guid) ? CreateScalarWriter<Guid>(key, access, instance, ignoreCondition)
                : scalar == typeof(bool) ? CreateScalarWriter<bool>(key, access, instance, ignoreCondition)
                : CreateObjectWriter(key, access, instance, ignoreCondition);
            result.Add(writer);
        }

        return result.ToArray();
    }

    private static QueryWriter CreateScalarWriter<T>(string key, MemberExpression access, ParameterExpression instance, JsonIgnoreCondition condition)
        where T : struct, IEquatable<T>
    {
        // A present nullable zero is distinct from the default of Nullable<T>.
        bool skipDefault = condition == JsonIgnoreCondition.WhenWritingDefault && access.Type == typeof(T);
        bool skipNull = condition is JsonIgnoreCondition.WhenWritingNull or JsonIgnoreCondition.WhenWritingDefault;
        Expression body = access.Type == typeof(T) ? Expression.Convert(access, typeof(T?)) : access;
        Func<object, T?> getter = Expression.Lambda<Func<object, T?>>(body, instance).Compile();

        return (object obj, ref PooledStringBuilder builder) =>
        {
            T? value = getter(obj);
            if (value.HasValue ? skipDefault && value.Value.Equals(default) : skipNull)
                return;

            builder.Append(builder.Length == 0 ? '?' : '&');
            builder.Append(key);
            if (!value.HasValue)
                return;

            T scalar = value.GetValueOrDefault();
            if (scalar is int number)
                builder.Append(number);
            else if (scalar is long longNumber)
                builder.Append(longNumber);
            else if (scalar is Guid guid)
                guid.TryFormat(builder.AppendSpan(36), out _);
            else if (scalar is bool flag)
                builder.Append(flag ? "true" : "false");
        };
    }

    [RequiresUnreferencedCode("Inspects properties of runtime types that cannot be statically analyzed. Preserve the reflected properties when trimming.")]
    [RequiresDynamicCode("Serializing query values of runtime types may require runtime code generation.")]
    private static QueryWriter CreateObjectWriter(string key, MemberExpression access, ParameterExpression instance, JsonIgnoreCondition condition)
    {
        UnaryExpression boxed = Expression.Convert(access, typeof(object));
        Func<object, object?> getter = Expression.Lambda<Func<object, object?>>(boxed, instance).Compile();
        bool skipNull = condition is JsonIgnoreCondition.WhenWritingNull or JsonIgnoreCondition.WhenWritingDefault;
        bool skipDefault = condition == JsonIgnoreCondition.WhenWritingDefault && access.Type.IsValueType;
        object? defaultValue = skipDefault ? Activator.CreateInstance(access.Type) : null;

        return (object obj, ref PooledStringBuilder builder) =>
        {
            object? raw = getter(obj);
            if (raw is null ? skipNull : skipDefault && raw.Equals(defaultValue))
                return;

            builder.Append(builder.Length == 0 ? '?' : '&');
            builder.Append(key);
            if (raw is string text)
                AppendEscaped(ref builder, text);
            else if (raw is Guid guid)
                guid.TryFormat(builder.AppendSpan(36), out _);
            else if (raw is int number)
                builder.Append(number);
            else if (raw is long longNumber)
                builder.Append(longNumber);
            else
                AppendEscaped(ref builder, FormatQueryValue(raw));
        };
    }

    [RequiresUnreferencedCode("Inspects properties of runtime types that cannot be statically analyzed. Preserve the reflected properties when trimming.")]
    [RequiresDynamicCode("Serializing query values of runtime types may require runtime code generation.")]
    private static string FormatQueryValue(object? value)
    {
        if (value is null)
            return string.Empty;

        string text = value switch
        {
            bool boolValue => boolValue ? "true" : "false",
            char charValue => charValue.ToString(),
            Enum enumValue => enumValue.ToString(),
            IFormattable formattable when value.GetType().IsPrimitive || value is decimal or DateTime or DateTimeOffset or Guid =>
                formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
            _ => JsonSerializer.SerializeToElement(value, value.GetType()).ToString()
        };

        return text;
    }

    /// <summary>
    /// Logs any properties of the given object that are null.
    /// </summary>
    /// <param name="obj">The object to inspect for null properties. Can be null.</param>
    /// <param name="logger">The logger to use for logging null properties.</param>
    [RequiresUnreferencedCode("Inspects properties of runtime types that cannot be statically analyzed. Preserve the reflected properties when trimming.")]
    public static void LogNullPropertiesViaReflection(this object? obj, ILogger logger)
    {
        if (obj is null)
        {
            logger.LogWarning("LogNullProperties: Object is null");
            return;
        }

        if (!logger.IsEnabled(LogLevel.Information))
            return;

        Type objectType = obj.GetType();
        PropertyInfo[] properties = GetReadablePublicProperties(objectType);
        List<string>? nullProperties = null;

        foreach (PropertyInfo property in properties)
        {
            if (property.GetValue(obj) is null)
            {
                (nullProperties ??= []).Add($"{property.Name} (Type: {property.PropertyType.Name})");
            }
        }

        if (nullProperties is not null)
        {
            string nullPropertiesString = nullProperties.ToCommaSeparatedString(true);
            logger.LogInformation("LogNullProperties: Type ({parentType}), Null properties: {nullPropertiesString}", objectType.FullName, nullPropertiesString);
        }
        else
        {
            logger.LogInformation("LogNullProperties: Type: {parentType}, No null properties found", objectType.FullName);
        }
    }

    /// <summary>
    /// Logs the properties of an object that are null, including nested objects, as a JSON string.
    /// </summary>
    /// <param name="obj">The object to inspect for null properties.</param>
    /// <param name="logger">The logger to use for logging the null properties.</param>
    [RequiresUnreferencedCode("Inspects properties of runtime types that cannot be statically analyzed. Preserve the reflected properties when trimming.")]
    public static void LogNullPropertiesRecursivelyAsJsonViaReflection(this object? obj, ILogger logger)
    {
        if (obj is null)
        {
            logger.LogWarning("LogNullPropertiesAsJson: Object is null");
            return;
        }

        if (!logger.IsEnabled(LogLevel.Information))
            return;

        Type objectType = obj.GetType();

        Dictionary<string, object?>? nullPropertiesTree = GetNullPropertiesTree(obj, objectType,
            new HashSet<object>(ReferenceEqualityComparer.Instance));

        if (nullPropertiesTree is not null)
        {
            string? jsonString = JsonUtil.Serialize(nullPropertiesTree, LibraryJsonContext.Get<Dictionary<string, object?>>());
            logger.LogInformation("LogNullPropertiesAsJson: Type ({objectType}), Null properties tree: {jsonString}", objectType.FullName, jsonString);
        }
        else
        {
            logger.LogInformation("LogNullPropertiesAsJson: Type: {objectType}, No null properties found", objectType.FullName);
        }
    }

    [RequiresUnreferencedCode("Inspects properties of runtime types that cannot be statically analyzed. Preserve the reflected properties when trimming.")]
    private static Dictionary<string, object?>? GetNullPropertiesTree(object obj, Type objectType, HashSet<object> visited)
    {
        if (!visited.Add(obj))
            return null;

        PropertyInfo[] properties = GetReadablePublicProperties(objectType);
        Dictionary<string, object?>? tree = null;

        // Don't descend into most framework types (except we still handle IEnumerable separately below)
        // This avoids spelunking into things like List<T> internals via properties.
        static bool IsFrameworkLeaf(Type t) => t.Namespace is string ns &&
                                                      (ns.StartsWith("System", StringComparison.Ordinal) ||
                                                       ns.StartsWith("Microsoft", StringComparison.Ordinal));

        foreach (PropertyInfo prop in properties)
        {
            object? value;
            try
            {
                value = prop.GetValue(obj);
            }
            catch
            {
                // Some framework props can throw; skip them
                continue;
            }

            if (value is null)
            {
                (tree ??= [])[prop.Name] = null;
                continue;
            }

            // 1) Collections FIRST (excluding string)
            if (value is IEnumerable enumerable && value is not string)
            {
                List<object?>? list = null;
                foreach (object? item in enumerable)
                {
                    if (item is null)
                    {
                        (list ??= []).Add(null);
                        continue;
                    }

                    Type itemType = item.GetType();
                    if (IsFrameworkLeaf(itemType))
                    {
                        // We don't reflect into framework types here; only record nulls of nested objects,
                        // so ignore non-null leaf items.
                        continue;
                    }

                    Dictionary<string, object?>? itemTree = GetNullPropertiesTree(item, itemType, visited);
                    if (itemTree is not null)
                        (list ??= []).Add(itemTree);
                }

                if (list is not null)
                    (tree ??= [])[prop.Name] = list;

                continue;
            }

            // 2) Complex reference types (non-value, non-string)
            if (!prop.PropertyType.IsValueType && prop.PropertyType != typeof(string))
            {
                Type valueType = value.GetType();

                // Avoid descending into most framework types (e.g., DateTimeOffset, Uri, List<T> internals, etc.)
                if (IsFrameworkLeaf(valueType))
                    continue;

                Dictionary<string, object?>? sub = GetNullPropertiesTree(value, valueType, visited);
                if (sub is not null)
                    (tree ??= [])[prop.Name] = sub;

                continue;
            }

            // Value types and strings: nothing to do (we only record nulls)
        }

        return tree;
    }

    /// <summary>
    /// Converts an object into a human-readable string representation, including its public properties.
    /// </summary>
    /// <param name="obj">The object to be converted into a readable string.</param>
    /// <param name="indentLevel">The indentation level used for formatting nested objects and collections. Default is 0.</param>
    /// <returns>A formatted string representation of the object's properties and their values.</returns>
    /// <remarks>
    /// - If the object is <c>null</c>, the method returns the string <c>"null"</c>.
    /// - If the object contains enumerable properties (excluding strings), each element is indented and listed.
    /// - If the object contains nested class instances, they are recursively processed with increased indentation.
    /// - Primitive and string properties are displayed directly alongside their values.
    /// </remarks>
    /// <example>
    /// Example usage:
    /// <code>
    /// var person = new Person { Name = "Alice", Age = 30 };
    /// string readableString = person.ToReadableStringViaReflection();
    /// Console.WriteLine(readableString);
    /// </code>
    /// Output:
    /// <code>
    /// Name: Alice
    /// Age: 30
    /// </code>
    /// </example>
    [Pure]
    [RequiresUnreferencedCode("Inspects properties of runtime types that cannot be statically analyzed. Preserve the reflected properties when trimming.")]
    public static string ToReadableStringViaReflection(this object obj, int indentLevel = 0)
    {
        if (obj == null)
            return "null";

        var stringBuilder = new PooledStringBuilder();
        try
        {
            AppendReadableString(obj, indentLevel, ref stringBuilder);
            return stringBuilder.ToString();
        }
        finally
        {
            stringBuilder.Dispose();
        }
    }

    [RequiresUnreferencedCode("Inspects properties of runtime types that cannot be statically analyzed. Preserve the reflected properties when trimming.")]
    private static void AppendReadableString(object? obj, int indentLevel, ref PooledStringBuilder stringBuilder)
    {
        if (obj is null)
        {
            stringBuilder.Append("null");
            return;
        }

        Type type = obj.GetType();
        PropertyInfo[] properties = GetReadablePublicProperties(type);
        int indentLength = indentLevel * 2;
        ArgumentOutOfRangeException.ThrowIfNegative(indentLength, "count");

        foreach (PropertyInfo property in properties)
        {
            object? value = property.GetValue(obj, null);

            stringBuilder.Append(' ', indentLength);
            stringBuilder.Append(property.Name);
            stringBuilder.Append(':');

            if (value == null)
            {
                stringBuilder.Append(" null");
                stringBuilder.AppendLine();
            }
            else if (value is IEnumerable enumerable and not string)
            {
                stringBuilder.AppendLine();

                foreach (object? item in enumerable)
                {
                    AppendReadableString(item, indentLevel + 1, ref stringBuilder);
                }
            }
            else if (value.GetType()
                          .IsClass && !value.GetType()
                                            .IsPrimitive && value is not string)
            {
                stringBuilder.AppendLine();
                AppendReadableString(value, indentLevel + 1, ref stringBuilder);
            }
            else
            {
                stringBuilder.Append(' ');
                stringBuilder.Append(value.ToString());
                stringBuilder.AppendLine();
            }
        }
    }

    [RequiresUnreferencedCode("Inspects properties of runtime types that cannot be statically analyzed. Preserve the reflected properties when trimming.")]
    private static PropertyInfo[] GetReadablePublicProperties(Type type) =>
        _publicPropCache.GetOrAdd(type, static t =>
        {
            PropertyInfo[] raw = t.GetProperties(BindingFlags.Instance | BindingFlags.Public);
            var count = 0;

            for (var i = 0; i < raw.Length; i++)
            {
                PropertyInfo property = raw[i];
                if (property.CanRead && property.GetIndexParameters().Length == 0)
                    count++;
            }

            if (count == raw.Length)
                return raw;

            var filtered = new PropertyInfo[count];
            var destination = 0;

            for (var i = 0; i < raw.Length; i++)
            {
                PropertyInfo property = raw[i];
                if (property.CanRead && property.GetIndexParameters().Length == 0)
                    filtered[destination++] = property;
            }

            return filtered;
        });

    [RequiresUnreferencedCode("Inspects properties of runtime types that cannot be statically analyzed. Preserve the reflected properties when trimming.")]
    private static (PropertyInfo[] Props, string[] Names) GetDeclaredProperties(Type type) =>
        _declaredPropCache.GetOrAdd(type, static t =>
        {
            PropertyInfo[] raw = t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            var count = 0;

            for (var i = 0; i < raw.Length; i++)
            {
                PropertyInfo property = raw[i];
                if (property.CanRead && property.GetIndexParameters().Length == 0)
                    count++;
            }

            var props = new PropertyInfo[count];
            var names = new string[count];
            var destination = 0;

            for (var i = 0; i < raw.Length; i++)
            {
                PropertyInfo property = raw[i];
                if (!property.CanRead || property.GetIndexParameters().Length != 0)
                    continue;

                props[destination] = property;
                names[destination] = property.GetCustomAttribute<JsonPropertyNameAttribute>(false)?.Name ?? property.Name;
                destination++;
            }

            return (props, names);
        });
}
