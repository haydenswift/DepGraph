using Microsoft.Extensions.DependencyInjection;
using SampleApp.Core;
using System.Reflection;

var services = new ServiceCollection();

// Direct DI registration: a normal extension-method call that the semantic model
// resolves cleanly to Microsoft.Extensions.DependencyInjection.Abstractions.
services.AddSingleton<IGreeter, Greeter>();

var provider = services.BuildServiceProvider();
var greeter = provider.GetRequiredService<IGreeter>();
Console.WriteLine(greeter.Greet("DependencyIntel"));

// Transitive/project-mediated usage: Api never references Newtonsoft.Json directly,
// but calling into Core exercises Newtonsoft.Json functionality at runtime.
// A naive "does this project's source reference the package's symbols" check will say
// Api does NOT use Newtonsoft.Json, which is true for direct symbol references but
// misleading for blast-radius purposes (Api's behavior still depends on it transitively).
var payload = JsonHelper.Serialize(new { name = "hayden", role = "founder" });
Console.WriteLine(payload);

// Reflection-based usage: a known static-analysis blind spot.
// This loads and invokes Newtonsoft.Json purely by string name, so the semantic model
// never sees a symbol reference to Newtonsoft.Json.JsonConvert here, even though the
// package is used at runtime.
var jsonConvertType = Type.GetType("Newtonsoft.Json.JsonConvert, Newtonsoft.Json");
var serializeMethod = jsonConvertType?.GetMethod("SerializeObject", new[] { typeof(object) });
var reflectedResult = serializeMethod?.Invoke(null, new object?[] { new { via = "reflection" } });
Console.WriteLine(reflectedResult);

public interface IGreeter
{
    string Greet(string name);
}

public sealed class Greeter : IGreeter
{
    public string Greet(string name) => $"Hello, {name}!";
}
