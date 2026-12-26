namespace DepGraph.Core;

internal static class HtmlReportRenderer
{
    public static string Render(string graphJson)
    {
        var css = ReadResource("DepGraph.Web.app.css");
        var script = ReadResource("DepGraph.Web.app.js");

        return $$"""
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>DepGraph Dependency Report</title>
  <style>{{css}}</style>
</head>
<body>
  <div id="root"></div>
  <script type="application/json" id="depgraph-data">{{graphJson}}</script>
  <script>{{script}}</script>
</body>
</html>
""";
    }

    private static string ReadResource(string name)
    {
        using var stream = typeof(HtmlReportRenderer).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing embedded web asset: {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
