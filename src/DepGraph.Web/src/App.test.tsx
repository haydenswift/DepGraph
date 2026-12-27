import { renderToStaticMarkup } from "react-dom/server";
import { afterEach, expect, it, vi } from "vitest";
import { App } from "./App";
import type { GraphReport } from "./model";

const report: GraphReport = {
	schemaVersion: 1,
	nodes: [],
	edges: [],
	architectureEdges: [],
	evidence: [],
	packages: [],
	workspaceWarnings: [],
	workspaceWarningsAvailable: true,
	analysisHealth: { projectOutcomes: [], restoreWarnings: [] },
	dependencyGraphs: [],
	solution: "Example.sln",
	analyzedAt: "2026-01-01",
	architectureAvailable: true,
};

afterEach(() => vi.unstubAllGlobals());

function renderDashboard(analyzed: boolean) {
	vi.stubGlobal("document", {
		querySelector: (selector: string) => ({
			getAttribute: () =>
				selector.includes("depgraph-analyzed") ? String(analyzed) : "token",
		}),
	});
	return renderToStaticMarkup(<App report={report} />);
}

it("offers the first analysis from the health view header", () => {
	const html = renderDashboard(false);
	expect(html).toContain('aria-pressed="true">Analyse');
	expect(html).toMatch(
		/<header[^>]*><h2 id="health-title">Analysis Health Check<\/h2><button[^>]*>Run analysis<\/button><\/header>/,
	);
	expect(html).toContain("<main hidden=");
});

it("shows the recorded health report on Analyse", () => {
	const html = renderDashboard(true);
	expect(html).toContain("Run analysis again");
	expect(html).toContain("Analysis Health Check");
	expect(html).toContain("Example.sln");
	expect(html).toContain("<main hidden=");
});

it("explains how to run analysis when viewing an offline report", () => {
	vi.stubGlobal("document", { querySelector: () => null });
	const html = renderToStaticMarkup(<App report={report} />);
	expect(html).toContain("Analysis Health Check");
	expect(html).toContain("open the local dashboard");
	expect(html).not.toMatch(/<button[^>]*>Run analysis/);
});
