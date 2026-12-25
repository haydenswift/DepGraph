using DepGraph.Cli.Commands;

var root = new DepGraphRootCommand();
return await root.Parse(args).InvokeAsync();
