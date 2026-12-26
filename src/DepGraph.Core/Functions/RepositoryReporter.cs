using System.Text;
using System.Text.Json;

namespace DepGraph.Core;

public sealed class RepositoryReporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public Task<string> GenerateAsync(
        string rootDirectory,
        string? packageId,
        string format)
    {
        var normalizedFormat = format.Trim().ToLowerInvariant();
        if (normalizedFormat is not ("text" or "json" or "html"))
            throw new ArgumentException("Output format must be 'text', 'json', or 'html'.", nameof(format));

        var paths = DepGraphPaths.FromRepository(rootDirectory);
        var reportPath = Path.Combine(paths.ReportsDirectory, "analysis.json");
        if (!File.Exists(reportPath))
            throw new FileNotFoundException(
                "Analysis report not found. Run 'depgraph analyze' first.",
                reportPath);

        using var document = JsonDocument.Parse(File.ReadAllBytes(reportPath));
        var root = document.RootElement;

        var packages = JsonSerializer.Deserialize<IReadOnlyList<PackageProfile>>(
            root.GetProperty("packages").GetRawText(),
            JsonOptions) ?? [];

        var selected = packages;
        if (!string.IsNullOrWhiteSpace(packageId))
        {
            selected = packages
                .Where(package => package.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (normalizedFormat == "json")
            return Task.FromResult(GenerateJson(root, selected));

        if (normalizedFormat == "html")
        {
            var outputPath = Path.Combine(paths.ReportsDirectory, "dependency-graph.html");
            File.WriteAllText(outputPath, GenerateHtml(root, selected));
            return Task.FromResult(outputPath);
        }

        return Task.FromResult(GenerateText(root, selected, packageId));
    }

    private static string GenerateJson(JsonElement root, IReadOnlyList<PackageProfile> packages)
    {
        var result = new
        {
            schemaVersion = root.TryGetProperty("schemaVersion", out var schemaVersion)
                ? schemaVersion.GetInt32()
                : 1,
            solution = root.TryGetProperty("solution", out var solution)
                ? solution.GetString()
                : null,
            analyzedAt = root.TryGetProperty("analyzedAt", out var analyzedAt)
                ? analyzedAt.GetString()
                : null,
            projectCount = root.TryGetProperty("projectCount", out var projectCount)
                ? projectCount.GetInt32()
                : 0,
            packageCount = packages.Count,
            packages
        };

        return JsonSerializer.Serialize(result, JsonOptions);
    }

    private static string GenerateText(
        JsonElement root,
        IReadOnlyList<PackageProfile> packages,
        string? packageId)
    {
        var builder = new StringBuilder();
        var solution = root.TryGetProperty("solution", out var solutionElement)
            ? solutionElement.GetString()
            : null;
        var analyzedAt = root.TryGetProperty("analyzedAt", out var analyzedAtElement)
            ? analyzedAtElement.GetString()
            : null;

        builder.AppendLine("DepGraph dependency report");
        if (!string.IsNullOrWhiteSpace(solution))
            builder.AppendLine($"Solution: {solution}");
        if (!string.IsNullOrWhiteSpace(analyzedAt))
            builder.AppendLine($"Analyzed: {analyzedAt}");

        if (!string.IsNullOrWhiteSpace(packageId) && packages.Count == 0)
        {
            builder.AppendLine();
            builder.AppendLine($"Package '{packageId}' was not found.");
            return builder.ToString().TrimEnd();
        }

        builder.AppendLine($"Packages: {packages.Count}");

        foreach (var package in packages)
        {
            builder.AppendLine();
            builder.AppendLine($"{package.PackageId} {package.ResolvedVersion}");
            builder.AppendLine($"  Direct projects: {FormatProjects(package.DirectProjects)}");
            builder.AppendLine($"  Transitive projects: {FormatProjects(package.TransitiveProjects)}");
            builder.AppendLine($"  Usage sites: {package.UsageHits.Count}");

            foreach (var hit in package.UsageHits)
            {
                builder.AppendLine(
                    $"    - {hit.ProjectName}/{hit.File}:{hit.Line} - {hit.Symbol} ({hit.Confidence})");
            }
        }

        return builder.ToString().TrimEnd();
    }

    private static string GenerateHtml(
        JsonElement root,
        IReadOnlyList<PackageProfile> packages)
    {
        var projectNames = packages
            .SelectMany(package => package.DirectProjects
                .Concat(package.TransitiveProjects)
                .Concat(package.UsageHits.Select(hit => hit.ProjectName)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var projectNodes = projectNames.Select(name => new
        {
            id = $"project:{name}",
            packageId = (string?)null,
            version = (string?)null,
            label = name,
            type = "project"
        });
        var packageNodes = packages.Select(package => new
        {
            id = $"package:{package.PackageId}",
            packageId = (string?)package.PackageId,
            version = (string?)package.ResolvedVersion,
            label = $"{package.PackageId} {package.ResolvedVersion}",
            type = "package"
        });
        var graphNodes = projectNodes.Concat(packageNodes).ToArray();

        var graphEdges = packages
            .SelectMany(package => package.DirectProjects
                .Select(project => new
                {
                    source = $"project:{project}",
                    target = $"package:{package.PackageId}",
                    kind = "direct",
                    label = "Direct"
                })
                .Concat(package.TransitiveProjects.Select(project => new
                {
                    source = $"project:{project}",
                    target = $"package:{package.PackageId}",
                    kind = "transitive",
                    label = "Transitive"
                })))
            .DistinctBy(edge => $"{edge.source}|{edge.target}|{edge.kind}")
            .ToArray();

        var graphEvidence = packages
            .SelectMany(package => package.UsageHits.Select(hit => new
            {
                packageId = package.PackageId,
                projectName = hit.ProjectName,
                file = hit.File,
                line = hit.Line,
                symbol = hit.Symbol,
                confidence = hit.Confidence,
                isDirect = hit.IsDirect
            }))
            .ToArray();

        var graphJson = JsonSerializer.Serialize(
            new { nodes = graphNodes, edges = graphEdges, evidence = graphEvidence },
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
            .Replace("</", "<\\/", StringComparison.Ordinal);

        var solution = root.TryGetProperty("solution", out var solutionElement)
            ? solutionElement.GetString() ?? ""
            : "";
        var analyzedAt = root.TryGetProperty("analyzedAt", out var analyzedAtElement)
            ? analyzedAtElement.GetString() ?? ""
            : "";

        return $$"""
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>DepGraph Dependency Report</title>
  <style>
    :root { color-scheme: light dark; --bg:#111827; --panel:#1f2937; --text:#f9fafb; --muted:#9ca3af; --line:#4b5563; --project:#38bdf8; --package:#a78bfa; --direct:#34d399; --transitive:#fbbf24; }
    * { box-sizing:border-box; }
    body { margin:0; font-family:-apple-system,BlinkMacSystemFont,"Segoe UI",sans-serif; background:var(--bg); color:var(--text); }
    header { display:flex; align-items:center; justify-content:space-between; gap:1rem; padding:1rem 1.25rem; border-bottom:1px solid var(--line); }
    h1 { margin:0; font-size:1.15rem; }
    .meta { color:var(--muted); font-size:.85rem; text-align:right; }
    main { display:grid; grid-template-columns:minmax(0,1fr) 340px; height:calc(100vh - 116px); }
    #graph { position:relative; overflow:hidden; min-height:400px; }
    svg { width:100%; height:100%; display:block; }
    #toolbar { display:flex; align-items:center; gap:.65rem; padding:.55rem 1.25rem; border-bottom:1px solid var(--line); }
    #search { width:min(360px,32vw); padding:.45rem .65rem; border:1px solid var(--line); border-radius:7px; background:var(--panel); color:var(--text); }
    #toolbar label { color:var(--muted); font-size:.82rem; white-space:nowrap; }
    #toolbar button { padding:.42rem .65rem; border:1px solid var(--line); border-radius:7px; background:var(--panel); color:var(--text); cursor:pointer; }
    #toolbar button:hover { border-color:var(--project); }
    #graphStats { margin-left:auto; color:var(--muted); font-size:.82rem; white-space:nowrap; }
    aside { border-left:1px solid var(--line); overflow:auto; padding:1rem; background:color-mix(in srgb,var(--panel) 65%,transparent); }
    .legend { display:flex; gap:.75rem; flex-wrap:wrap; margin-bottom:.75rem; }
    .legend span { font-size:.8rem; color:var(--muted); }
    .dot { display:inline-block; width:.65rem; height:.65rem; border-radius:50%; margin-right:.35rem; }
    #details { line-height:1.45; }
    #details h2 { font-size:1rem; margin:.25rem 0 .75rem; }
    #details h3 { font-size:.9rem; margin:1rem 0 .4rem; }
    #details p, #details li { font-size:.85rem; color:var(--muted); }
    #details ul { padding-left:1.1rem; }
    #details code { color:var(--text); word-break:break-word; }
    .edge { stroke:var(--line); stroke-width:2; fill:none; marker-end:url(#arrow); opacity:.75; }
    .edge.direct { stroke:var(--direct); }
    .edge.transitive { stroke:var(--transitive); stroke-dasharray:6 4; }
    .node rect { rx:12; stroke:var(--text); stroke-opacity:.25; stroke-width:1; }
    .node.project rect { fill:var(--project); }
    .node.package rect { fill:var(--package); }
    .node text { fill:#111827; font-size:12px; font-weight:700; pointer-events:none; }
    .node.selected rect { stroke:#fff; stroke-width:3; }
    @media (max-width:900px) { main { grid-template-columns:1fr; grid-template-rows:minmax(420px,65vh) auto; height:auto; } aside { border-left:0; border-top:1px solid var(--line); min-height:260px; } }
  </style>
</head>
<body>
  <header>
    <h1>Dependency Graph</h1>
    <div class="meta">
      <div>{{EscapeHtml(solution)}}</div>
      <div>{{EscapeHtml(analyzedAt)}}</div>
    </div>
  </header>
  <div id="toolbar">
    <input id="search" type="search" placeholder="Search projects or packages..." aria-label="Search graph">
    <label><input id="showDirect" type="checkbox" checked> Direct</label>
    <label><input id="showTransitive" type="checkbox" checked> Transitive</label>
    <button id="zoomOut" type="button" title="Zoom out">−</button>
    <button id="zoomIn" type="button" title="Zoom in">+</button>
    <button id="fitGraph" type="button" title="Fit graph to view">Fit</button>
    <span id="graphStats"></span>
  </div>
  <main>
    <section id="graph" aria-label="Full dependency graph">
      <svg id="canvas" role="img" aria-label="Project and package dependency graph">
        <defs><marker id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path d="M 0 0 L 10 5 L 0 10 z" fill="#9ca3af"/></marker></defs>
      </svg>
    </section>
    <aside>
      <div class="legend">
        <span><i class="dot" style="background:var(--project)"></i>Project</span>
        <span><i class="dot" style="background:var(--package)"></i>Package</span>
        <span><i class="dot" style="background:var(--direct)"></i>Direct</span>
        <span><i class="dot" style="background:var(--transitive)"></i>Transitive</span>
      </div>
      <div id="details"><h2>Graph summary</h2><p>Select a node to inspect its evidence.</p></div>
    </aside>
  </main>
  <script>
    const graph = {{graphJson}};
    const svg = document.getElementById('canvas');
    const details = document.getElementById('details');
    const search = document.getElementById('search');
    const showDirect = document.getElementById('showDirect');
    const showTransitive = document.getElementById('showTransitive');
    const graphStats = document.getElementById('graphStats');
    let selected = null;
    let view = null;
    let canvasSize = null;
    let drag = null;

    function escapeText(value) {
      return String(value ?? '').replace(/[&<>"']/g, char => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#039;'})[char]);
    }

    function visibleGraph() {
      const query = search.value.trim().toLowerCase();
      const includeKinds = new Set();
      if (showDirect.checked) includeKinds.add('direct');
      if (showTransitive.checked) includeKinds.add('transitive');

      const edges = graph.edges.filter(edge => includeKinds.has(edge.kind));
      const connectedIds = new Set();
      for (const edge of edges) {
        if (!query ||
            edge.source.toLowerCase().includes(query) ||
            edge.target.toLowerCase().includes(query)) {
          connectedIds.add(edge.source);
          connectedIds.add(edge.target);
        }
      }

      let nodes = graph.nodes;
      if (query) {
        nodes = nodes.filter(node =>
          node.label.toLowerCase().includes(query) ||
          connectedIds.has(node.id));
      }
      const visibleIds = new Set(nodes.map(node => node.id));
      const visibleEdges = edges.filter(edge =>
        visibleIds.has(edge.source) && visibleIds.has(edge.target));
      return { nodes, edges: visibleEdges };
    }

    function layout(nodes) {
      const rect = svg.getBoundingClientRect();
      const width = rect.width || 900;
      const height = rect.height || 600;
      const projects = nodes.filter(n => n.type === 'project');
      const packages = nodes.filter(n => n.type === 'package');
      const positions = {};
      const columns = Math.max(2, Math.min(5, Math.ceil(width / 210)));

      projects.forEach((node, index) => {
        const y = projects.length === 1 ? height / 2 : 90 + index * ((height - 180) / (projects.length - 1));
        positions[node.id] = { x: 170, y };
      });
      packages.forEach((node, index) => {
        const row = Math.floor(index / columns);
        const column = index % columns;
        positions[node.id] = { x: 330 + column * 180, y: 70 + row * 76 };
      });

      const gridWidth = packages.length
        ? 330 + Math.min(columns, packages.length) * 180 + 110
        : 400;
      const gridHeight = packages.length
        ? 140 + Math.ceil(packages.length / columns) * 76
        : height;
      return {
        width: Math.max(width, gridWidth),
        height: Math.max(height, gridHeight),
        positions
      };
    }

    function draw() {
      const visible = visibleGraph();
      const { width, height, positions } = layout(visible.nodes);
      canvasSize = { width, height };
      if (!view) view = { x: 0, y: 0, w: width, h: height };
      svg.querySelectorAll('.edge,.node').forEach(element => element.remove());
      svg.setAttribute('viewBox', `0 0 ${width} ${height}`);
      svg.setAttribute('viewBox', `${view.x} ${view.y} ${view.w} ${view.h}`);
      graphStats.textContent = `${visible.nodes.length} nodes · ${visible.edges.length} edges`;

      for (const edge of visible.edges) {
        const source = positions[edge.source];
        const target = positions[edge.target];
        if (!source || !target) continue;
        const line = document.createElementNS('http://www.w3.org/2000/svg', 'path');
        const curve = Math.max(60, Math.abs(target.x - source.x) * .45);
        line.setAttribute('d', `M ${source.x + 75} ${source.y} C ${source.x + curve} ${source.y}, ${target.x - curve} ${target.y}, ${target.x - 75} ${target.y}`);
        line.setAttribute('class', `edge ${edge.kind}`);
        svg.appendChild(line);
      }
      for (const node of visible.nodes) {
        const position = positions[node.id];
        if (!position) continue;
        const group = document.createElementNS('http://www.w3.org/2000/svg', 'g');
        group.setAttribute('class', `node ${node.type}${selected === node.id ? ' selected' : ''}`);
        group.setAttribute('transform', `translate(${position.x - 75},${position.y - 22})`);
        group.style.cursor = 'pointer';
        const rect = document.createElementNS('http://www.w3.org/2000/svg', 'rect');
        rect.setAttribute('width', '150'); rect.setAttribute('height', '44');
        const text = document.createElementNS('http://www.w3.org/2000/svg', 'text');
        text.setAttribute('x', '75'); text.setAttribute('y', '18'); text.setAttribute('text-anchor', 'middle');
        text.textContent = node.label.length > 24 ? node.label.slice(0, 21) + '...' : node.label;
        const subtitle = document.createElementNS('http://www.w3.org/2000/svg', 'text');
        subtitle.setAttribute('x', '75'); subtitle.setAttribute('y', '34'); subtitle.setAttribute('text-anchor', 'middle');
        subtitle.setAttribute('font-size', '9'); subtitle.textContent = node.type;
        group.append(rect, text, subtitle);
        group.addEventListener('click', () => selectNode(node));
        svg.appendChild(group);
      }
    }

    function selectNode(node) {
      selected = node.id;
      draw();
      const evidence = node.type === 'project'
        ? graph.evidence.filter(item => item.projectName === node.label)
        : graph.evidence.filter(item => item.packageId === (node.packageId || node.label.split(' ')[0]));
      let html = `<h2>${escapeText(node.label)}</h2><p>${escapeText(node.type)} node${node.version ? ` · ${escapeText(node.version)}` : ''}</p>`;
      if (evidence.length) {
        html += '<h3>Usage evidence</h3><ul>';
        for (const item of evidence) {
          html += `<li><code>${escapeText(item.projectName)} / ${escapeText(item.file)}:${item.line}</code><br>${escapeText(item.symbol)}<br><small>${escapeText(item.confidence)}${item.isDirect ? ', direct' : ', transitive or indirect'}</small></li>`;
        }
        html += '</ul>';
      } else {
        html += '<h3>Usage evidence</h3><p>No source evidence is available.</p>';
      }
      details.innerHTML = html;
    }

    function zoom(factor) {
      if (!view) return;
      const nextWidth = view.w * factor;
      const nextHeight = view.h * factor;
      const cx = view.x + view.w / 2;
      const cy = view.y + view.h / 2;
      view = {
        x: cx - nextWidth / 2,
        y: cy - nextHeight / 2,
        w: nextWidth,
        h: nextHeight
      };
      draw();
    }

    function fit() {
      if (!canvasSize) return;
      view = { x: 0, y: 0, w: canvasSize.width, h: canvasSize.height };
      draw();
    }

    search.addEventListener('input', () => { selected = null; view = null; draw(); });
    showDirect.addEventListener('change', () => { selected = null; view = null; draw(); });
    showTransitive.addEventListener('change', () => { selected = null; view = null; draw(); });
    document.getElementById('zoomIn').addEventListener('click', () => zoom(.8));
    document.getElementById('zoomOut').addEventListener('click', () => zoom(1.25));
    document.getElementById('fitGraph').addEventListener('click', fit);

    svg.addEventListener('wheel', event => {
      event.preventDefault();
      const scale = event.deltaY > 0 ? 1.08 : .92;
      const rect = svg.getBoundingClientRect();
      if (!view) return;
      const mouseX = view.x + ((event.clientX - rect.left) / rect.width) * view.w;
      const mouseY = view.y + ((event.clientY - rect.top) / rect.height) * view.h;
      const nextWidth = view.w * scale;
      const nextHeight = view.h * scale;
      view = {
        x: mouseX - ((mouseX - view.x) / view.w) * nextWidth,
        y: mouseY - ((mouseY - view.y) / view.h) * nextHeight,
        w: nextWidth,
        h: nextHeight
      };
      draw();
    }, { passive:false });

    svg.addEventListener('pointerdown', event => {
      if (event.target.closest('.node')) return;
      drag = { x:event.clientX, y:event.clientY, view:{...view} };
      svg.setPointerCapture(event.pointerId);
    });
    svg.addEventListener('pointermove', event => {
      if (!drag || !view) return;
      const rect = svg.getBoundingClientRect();
      view.x = drag.view.x - ((event.clientX - drag.x) / rect.width) * drag.view.w;
      view.y = drag.view.y - ((event.clientY - drag.y) / rect.height) * drag.view.h;
      svg.setAttribute('viewBox', `${view.x} ${view.y} ${view.w} ${view.h}`);
    });
    svg.addEventListener('pointerup', event => {
      drag = null;
      svg.releasePointerCapture(event.pointerId);
    });

    window.addEventListener('resize', draw);
    draw();
  </script>
</body>
</html>
""";
    }

    private static string EscapeHtml(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);

    private static string FormatProjects(IReadOnlyList<string> projects) =>
        projects.Count == 0 ? "None" : string.Join(", ", projects);
}
