// The private fixture host (decision record 0006). It reuses the server composition and adds what only tests may do.
// The release image is built from Metashare.Server alone and never contains this project.
using Metashare.Server.Hosting;
using Metashare.TestHost;

var builder = MetashareHost.CreateBuilder(args, typeof(FixtureHostModule).Assembly);
var app = MetashareHost.Build(builder);
await app.RunAsync();
