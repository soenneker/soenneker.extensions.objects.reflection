using System;
using System.Text.Json.Serialization;

namespace Soenneker.Extensions.Objects.Reflection.Tests.Dtos;

internal sealed class ScalarQueryModel
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Omitted => 0;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int? Count => 0;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool? Enabled => false;

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long? Missing => null;

    public Guid? Id => Guid.Empty;
}
