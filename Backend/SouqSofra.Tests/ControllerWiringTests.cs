using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SouqSofra.API.Controllers;
using SouqSofra.API.Services;

namespace SouqSofra.Tests;

/// <summary>Guards against attributes landing on the wrong type (e.g. a DTO declared between a controller's attributes and its class).</summary>
public class ControllerWiringTests
{
    private static readonly Type[] ApiTypes = typeof(OrdersController).Assembly.GetTypes();

    [Fact]
    public void Only_controller_classes_carry_controller_attributes()
    {
        var misplaced = ApiTypes
            .Where(t => t.IsDefined(typeof(ControllerAttribute), inherit: true) || t.IsDefined(typeof(RouteAttribute), inherit: false))
            .Where(t => !typeof(ControllerBase).IsAssignableFrom(t))
            .Select(t => t.FullName)
            .ToList();
        Assert.Empty(misplaced);
    }

    [Theory]
    [InlineData(typeof(CustomerOrdersController), "api/customer/orders")]
    [InlineData(typeof(CustomerAuthController), "api/customer-auth")]
    public void Customer_controllers_keep_their_route(Type controller, string route) =>
        Assert.Equal(route, controller.GetCustomAttribute<RouteAttribute>()?.Template);

    [Fact]
    public void Customer_orders_require_customer_sign_in()
    {
        var authorize = typeof(CustomerOrdersController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.Equal(CustomerAuthDefaults.Scheme, authorize?.AuthenticationSchemes);
    }
}
