using AwesomeAssertions;
using Soenneker.Extensions.Objects.Reflection.Tests.Dtos;
using Soenneker.Tests.HostedUnit;
using Soenneker.Utils.Json;
using System;
using System.Text.Json.Serialization;
using System.Threading;

namespace Soenneker.Extensions.Objects.Reflection.Tests;

[ClassDataSource<Host>(Shared = SharedType.PerTestSession)]
public class ObjectReflectionExtensionTests : HostedUnitTest
{
    public ObjectReflectionExtensionTests(Host host) : base(host)
    {
    }

    [Test]
    public void ToQueryStringViaReflection_handles_null()
    {
        var user = AutoFaker.Generate<UserDto>();
        user.FirstName = null;

        string result = user.ToQueryStringViaReflection();
        result.Should().NotContain("firstName");
    }

    [Test]
    public void ToQueryStringViaCachedReflection_handles_null()
    {
        var user = AutoFaker.Generate<UserDto>();
        user.FirstName = null;

        string result = user.ToQueryStringViaCachedReflection();
        result.Should().NotContain("firstName");
    }

    [Test]
    public void ToQueryStringViaCachedReflection_lowercase_bool()
    {
        var user = AutoFaker.Generate<UserDto>();
        user.IsActive = true;

        string result = user.ToQueryStringViaCachedReflection();
        result.Should().NotContain("True");
    }

    [Test]
    public void ToQueryStringViaCachedReflection_escapes_json_property_names()
    {
        string result = new QueryNameModel {Value = "safe"}.ToQueryStringViaCachedReflection();

        result.Should().Be("?name%26admin=safe");
    }

    [Test]
    public void LogNullPropertiesViaReflection_should_log()
    {
        var obj = AutoFaker.Generate<UserDto>();
        obj.Address.AdditionalInfo = null;

        obj.LogNullPropertiesViaReflection(Logger);
    }

    [Test]
    public void LogNullPropertiesRecursivelyAsJsonViaReflection_should_log()
    {
        var obj = AutoFaker.Generate<UserDto>();
        obj.Address.AdditionalInfo = null!;
        obj.PhoneNumber = null!;

        obj.LogNullPropertiesRecursivelyAsJsonViaReflection(Logger);
    }

    [Test]
    public void ToQueryStringViaCachedReflection_preserves_nullable_defaults()
    {
        var model = new ScalarQueryModel();
        model.ToQueryStringViaCachedReflection().Should().Be("?count=0&enabled=false&missing=&id=00000000-0000-0000-0000-000000000000");
    }

    [Test]
    public void ToQueryStringViaCachedReflection_preserves_escaped_text_after_growth()
    {
        string text = new string('漢', 300) + "🌐&+/%";
        var model = new { Text = text, Limit = long.MinValue, Flag = true };
        model.ToQueryStringViaCachedReflection().Should().Be($"?text={Uri.EscapeDataString(text)}&limit=-9223372036854775808&flag=true");
    }

    private sealed class QueryNameModel
    {
        [JsonPropertyName("name&admin")]
        public required string Value { get; init; }
    }

    [Test]
    public void ToFormUrlEncodedContentViaReflection_should_throw_on_null()
    {
        object? obj = null;

        Action act = () => obj!.ToFormUrlEncodedContentViaReflection();
        act.Should().Throw<ArgumentNullException>();
    }

    [Test]
    public async System.Threading.Tasks.ValueTask ToFormUrlEncodedContentViaReflection_should_create_content(CancellationToken cancellationToken)
    {
        var obj = new { Name = "Test", Value = 123 };

        var result = obj.ToFormUrlEncodedContentViaReflection();
        result.Should().NotBeNull();

        string content = await result.ReadAsStringAsync(cancellationToken);
        content.Should().Contain("Name=Test");
        content.Should().Contain("Value=123");
    }

    [Test]
    public async System.Threading.Tasks.ValueTask ToFormUrlEncodedContentViaReflection_should_use_json_property_name(CancellationToken cancellationToken)
    {
        var user = AutoFaker.Generate<UserDto>();

        var result = user.ToFormUrlEncodedContentViaReflection();
        string content = await result.ReadAsStringAsync(cancellationToken);

        // Should use "firstName" from JsonPropertyName attribute, not "FirstName"
        if (user.FirstName != null)
        {
            content.Should().Contain("firstName=");
            content.Should().NotContain("FirstName=");
        }
    }

    [Test]
    public async System.Threading.Tasks.ValueTask ToFormUrlEncodedContentViaReflection_should_skip_null_properties(CancellationToken cancellationToken)
    {
        var user = AutoFaker.Generate<UserDto>();
        user.FirstName = null;

        var result = user.ToFormUrlEncodedContentViaReflection();
        string content = await result.ReadAsStringAsync(cancellationToken);

        content.Should().NotContain("firstName");
    }

    [Test]
    public async System.Threading.Tasks.ValueTask ToFormUrlEncodedContentViaReflection_should_handle_bool_values(CancellationToken cancellationToken)
    {
        var obj = new { IsActive = true, IsDeleted = false };

        var result = obj.ToFormUrlEncodedContentViaReflection();
        string content = await result.ReadAsStringAsync(cancellationToken);

        content.Should().Contain("IsActive=true");
        content.Should().Contain("IsDeleted=false");
    }

    [Test]
    public async System.Threading.Tasks.ValueTask ToFormUrlEncodedContentViaReflection_should_handle_numeric_types(CancellationToken cancellationToken)
    {
        var obj = new
        {
            IntValue = 42,
            DecimalValue = 123.45m,
            DoubleValue = 67.89,
            FloatValue = 10.5f
        };

        var result = obj.ToFormUrlEncodedContentViaReflection();
        string content = await result.ReadAsStringAsync(cancellationToken);

        content.Should().Contain("IntValue=42");
        content.Should().Contain("DecimalValue=123.45");
        content.Should().Contain("DoubleValue=67.89");
        content.Should().Contain("FloatValue=10.5");
    }

    [Test]
    public async System.Threading.Tasks.ValueTask ToFormUrlEncodedContentViaReflection_should_handle_datetime(CancellationToken cancellationToken)
    {
        var dateTime = new DateTime(2024, 1, 15, 10, 30, 0);
        var obj = new { CreatedAt = dateTime };

        var result = obj.ToFormUrlEncodedContentViaReflection();
        string content = await result.ReadAsStringAsync(cancellationToken);

        // DateTime should be formatted using InvariantCulture
        content.Should().Contain("CreatedAt=");
        content.Should().Contain("2024");
    }

    [Test]
    public async System.Threading.Tasks.ValueTask ToFormUrlEncodedContentViaReflection_should_handle_empty_object(CancellationToken cancellationToken)
    {
        var obj = new { };

        var result = obj.ToFormUrlEncodedContentViaReflection();
        string content = await result.ReadAsStringAsync(cancellationToken);

        content.Should().BeEmpty();
    }

    [Test]
    public async System.Threading.Tasks.ValueTask ToFormUrlEncodedContentViaReflection_should_handle_object_with_all_null_properties(CancellationToken cancellationToken)
    {
        var obj = new { Name = (string?)null, Value = (int?)null };

        var result = obj.ToFormUrlEncodedContentViaReflection();
        string content = await result.ReadAsStringAsync(cancellationToken);

        content.Should().BeEmpty();
    }

    [Test]
    public async System.Threading.Tasks.ValueTask ToFormUrlEncodedContentViaReflection_should_handle_string_with_special_characters(CancellationToken cancellationToken)
    {
        var obj = new { Message = "Hello & World" };

        var result = obj.ToFormUrlEncodedContentViaReflection();
        string content = await result.ReadAsStringAsync(cancellationToken);

        // FormUrlEncodedContent should URL-encode special characters
        content.Should().Contain("Message=");
    }

    [Test]
    public async System.Threading.Tasks.ValueTask ToFormUrlEncodedContentViaReflection_should_handle_multiple_properties(CancellationToken cancellationToken)
    {
        var user = AutoFaker.Generate<UserDto>();
        user.FirstName = "John";
        user.LastName = "Doe";
        user.IsActive = true;
        user.UserId = 123;

        var result = user.ToFormUrlEncodedContentViaReflection();
        string content = await result.ReadAsStringAsync(cancellationToken);

        content.Should().Contain("firstName=John");
        content.Should().Contain("LastName=Doe");
        content.Should().Contain("IsActive=true");
        content.Should().Contain("UserId=123");
    }

    [Test]
    public async System.Threading.Tasks.ValueTask ToFormUrlEncodedContentViaReflection_should_have_correct_content_type(CancellationToken cancellationToken)
    {
        var obj = new { Name = "Test" };

        var result = obj.ToFormUrlEncodedContentViaReflection();
        result.Headers.ContentType!.MediaType.Should().Be("application/x-www-form-urlencoded");
    }
}
