namespace Notification.Tests;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Notification.Infrastructure.Services.Recipients;
using Notification.Api.Filters;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
public sealed class NotificationRecipientResolverTests
{
    private const string Key="notification-contact-test-key-over-32-bytes";
    [Fact]public async Task ResolverUsesUserInternalContactContract_ValidatesRecipientIdentity(){
        var user=Guid.NewGuid();var handler=new Handler{Body=new{userId=user,email="verified@example.com"}};
        var resolver=Resolver(handler);Assert.Equal("verified@example.com",await resolver.ResolveAsync(user));
        Assert.Equal("/api/v1/internal/users/contact-info",handler.Path);
        Assert.Equal(HttpMethod.Post,handler.Method);
        Assert.Equal(user,handler.RequestedUserId);
        Assert.Equal(Key,handler.Key);
        Assert.False(handler.HasOldContactKey);
    }
    [Fact]public async Task ResolverRejectsWrongUser(){var handler=new Handler{Body=new{userId=Guid.NewGuid(),email="other@example.com"}};await Assert.ThrowsAsync<HttpRequestException>(()=>Resolver(handler).ResolveAsync(Guid.NewGuid()));}
    [Fact]public async Task MissingVerifiedContactIsNotDeliverySuccess(){Assert.Null(await Resolver(new Handler{Status=HttpStatusCode.NotFound}).ResolveAsync(Guid.NewGuid()));}
    [Fact]public async Task UnavailableContactLookupIsRetriedByWorker(){await Assert.ThrowsAsync<HttpRequestException>(()=>Resolver(new Handler{Status=HttpStatusCode.ServiceUnavailable}).ResolveAsync(Guid.NewGuid()));}
    [Fact]public async Task UnauthorizedContactLookupIsNotTreatedAsMissingRecipient(){await Assert.ThrowsAsync<HttpRequestException>(()=>Resolver(new Handler{Status=HttpStatusCode.Unauthorized}).ResolveAsync(Guid.NewGuid()));}
    [Theory][InlineData(null,false)][InlineData("wrong",false)][InlineData(Key,true)]
    public void EmailFilterRequiresValidStrongKey_WithoutTrustingNetwork(string? supplied,bool allowed){
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["InternalSecurity:ServiceKey"]=Key}).Build();
        var http=new DefaultHttpContext{RequestServices=new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider()};
        if(supplied is not null)http.Request.Headers["X-Internal-Service-Key"]=supplied;
        var filter=new AuthorizationFilterContext(new ActionContext(http,new RouteData(),new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor()),new List<IFilterMetadata>());
        new RequireServiceKeyOrRoleAttribute("service","admin").OnAuthorization(filter);
        if(allowed)Assert.Null(filter.Result);else Assert.Equal(401,Assert.IsType<ObjectResult>(filter.Result).StatusCode);
    }
    private static UserNotificationRecipientResolver Resolver(Handler handler)=>new(new HttpClient(handler){BaseAddress=new Uri("http://users.test/")},new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["InternalSecurity:ServiceKey"]=Key}).Build());
    private sealed class Handler:HttpMessageHandler{
        public object? Body;public HttpStatusCode Status=HttpStatusCode.OK;public string? Path,Key;public HttpMethod? Method;public Guid? RequestedUserId;public bool HasOldContactKey;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct){
            Path=r.RequestUri!.AbsolutePath;Method=r.Method;
            Key=r.Headers.GetValues("X-Internal-Service-Key").Single();
            HasOldContactKey=r.Headers.Contains("X-Notification-Contact-Key");
            RequestedUserId=(await r.Content!.ReadFromJsonAsync<ContactRequest>(cancellationToken:ct))?.UserId;
            return new HttpResponseMessage(Status){Content=JsonContent.Create(Body)};
        }
        private sealed record ContactRequest(Guid UserId);
    }
}
