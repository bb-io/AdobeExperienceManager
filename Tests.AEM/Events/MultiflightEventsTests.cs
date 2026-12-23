using System.Reflection;
using Apps.AEM.Constants;
using Apps.AEM.Events;
using Apps.AEM.Events.Models;
using Blackbird.Applications.SDK.Blueprints;
using Blackbird.Applications.SDK.Blueprints.Interfaces.CMS;
using Blackbird.Applications.Sdk.Common;
using Blackbird.Applications.Sdk.Common.Authentication;
using Blackbird.Applications.Sdk.Common.Invocation;
using Blackbird.Applications.Sdk.Common.Polling;
using Tests.AEM.Base;

namespace Tests.AEM.Events;

[TestClass]
public class MultiflightEventsTests
{
    private const string TwoHits = """{"hits":[{"jcr:path":"/content/a"},{"jcr:path":"/content/b"}]}""";

    private static InvocationContext CreateContext(FakeApiServer server) => new()
    {
        AuthenticationCredentialsProviders =
        [
            new AuthenticationCredentialsProvider(CredNames.BaseUrl, server.Url),
            new AuthenticationCredentialsProvider(CredNames.ConnectionType, ConnectionTypes.OnPremise),
            new AuthenticationCredentialsProvider(CredNames.Username, "user"),
            new AuthenticationCredentialsProvider(CredNames.Password, "password")
        ]
    };

    private static IEnumerable<object[]> PollingEventMethods => typeof(ContentPollingList).Assembly.GetTypes()
        .SelectMany(type => type.GetMethods())
        .Where(method => method.GetCustomAttribute<PollingEventAttribute>() is not null)
        .Select(method => new object[] { method.DeclaringType!, method.Name });

    [TestMethod]
    [DynamicData(nameof(PollingEventMethods))]
    public void PollingEvent_StartsOneFlightPerItem(Type eventList, string methodName)
    {
        var method = eventList.GetMethod(methodName)!;
        var outputType = GetOutputType(method);

        Assert.IsNotNull(method.GetCustomAttribute<MultipleEventsAttribute>());
        Assert.IsTrue(outputType.IsGenericType && outputType.GetGenericTypeDefinition() == typeof(List<>), $"Output is {outputType.Name}");
    }

    [TestMethod]
    [DynamicData(nameof(PollingEventMethods))]
    public async Task PollingEvent_FirstPoll_OnlyStoresBaseline(Type eventList, string methodName)
    {
        using var server = new FakeApiServer(_ => """{"hits":[],"items":[],"content":[]}""");
        var method = eventList.GetMethod(methodName)!;
        var arguments = method.GetParameters().Select(p => CreateArgument(p.ParameterType)).ToArray();

        dynamic poll = method.Invoke(Activator.CreateInstance(eventList, CreateContext(server)), arguments)!;
        var response = await poll;

        Assert.IsFalse((bool)response.FlyBird);
        Assert.IsNotNull((object?)response.Memory);
    }

    [TestMethod]
    public void BlueprintEvent_ReturnsSingleContentItems()
    {
        var method = typeof(ContentPollingList).GetMethod(nameof(ContentPollingList.OnContentCreatedOrUpdated))!;
        var blueprint = method.GetCustomAttributesData().Single(x => x.AttributeType == typeof(BlueprintEventDefinitionAttribute));

        Assert.AreEqual(BlueprintEvent.ContentCreatedOrUpdated, (BlueprintEvent)blueprint.ConstructorArguments.Single().Value!);
        Assert.IsTrue(typeof(IDownloadContentInput).IsAssignableFrom(GetOutputType(method).GetGenericArguments().Single()));
    }

    [TestMethod]
    public async Task OnContentCreatedOrUpdated_RemovesDuplicates()
    {
        using var server = new FakeApiServer(_ => """
            {"content":[
                {"path":"/content/a","title":"A","created":"2026-01-01T10:00:00Z","modified":"2026-01-02T10:00:00Z"},
                {"path":"/content/a","title":"A"},
                {"path":"/content/b","title":"B"}
            ]}
            """);
        var request = new PollingEventRequest<ContentMemory> { Memory = new ContentMemory { LastTriggeredTime = DateTime.UtcNow.AddHours(-1) } };

        var response = await new ContentPollingList(CreateContext(server)).OnContentCreatedOrUpdated(request, new OnContentCreatedOrUpdatedRequest());

        Assert.IsTrue(response.FlyBird);
        CollectionAssert.AreEqual(new[] { "/content/a", "/content/b" }, response.Result!.Select(content => content.ContentId).ToArray());
        Assert.AreEqual("A", response.Result![0].Title);
        Assert.AreNotEqual(default, response.Result![0].Created);
        Assert.AreNotEqual(default, response.Result![0].Modified);
    }

    [TestMethod]
    public async Task OnTagAdded_OnlyNewlyTaggedContentStartsFlights()
    {
        using var server = new FakeApiServer(_ => TwoHits);
        var request = new PollingEventRequest<TagsMemory> { Memory = new TagsMemory { ContentWithTagsObserved = ["/content/a"] } };

        var response = await new ContentPollingList(CreateContext(server)).OnTagAddedAsync(request, new OnTagsAddedRequest { Tags = ["tag"] });

        Assert.IsTrue(response.FlyBird);
        Assert.AreEqual("/content/b", response.Result!.Single().ContentId);
    }

    [TestMethod]
    public async Task OnPropertyUpdated_OnlyNewlyMatchedPagesStartFlights()
    {
        using var server = new FakeApiServer(_ => TwoHits);
        var request = new PollingEventRequest<PropertyUpdateMemory> { Memory = new PropertyUpdateMemory { ObservedPaths = ["/content/a"] } };
        var input = new OnPropertyUpdatedRequest { RootPath = "/content", PropertyName = "status", PropertyValue = "ready" };

        var response = await new ContentPollingList(CreateContext(server)).OnPropertyUpdatedAsync(request, input);

        Assert.IsTrue(response.FlyBird);
        Assert.AreEqual("/content/b", response.Result!.Single().ContentId);
    }

    private static Type GetOutputType(MethodInfo method) =>
        method.ReturnType.GetGenericArguments().Single().GetGenericArguments().Last();

    private static object? CreateArgument(Type type) => type == typeof(OnContentFragmentTagAddedRequest)
        ? new OnContentFragmentTagAddedRequest { Tags = ["tag"] }
        : type == typeof(OnPropertyUpdatedRequest)
            ? new OnPropertyUpdatedRequest { RootPath = "/content", PropertyName = "status", PropertyValue = "ready" }
            : Activator.CreateInstance(type);
}
