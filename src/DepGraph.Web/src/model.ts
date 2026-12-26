export interface GraphNode {
	id: string;
	label: string;
	type: "project" | "package";
	packageId: string | null;
	version: string | null;
}

export interface GraphEdge {
	source: string;
	target: string;
	kind: "direct" | "transitive" | "project-reference";
}

export interface UsageEvidence {
	packageId: string;
	projectName: string;
	file: string;
	line: number;
	symbol: string;
	confidence: string;
	isDirect: boolean;
}

export interface PackageSummary {
	packageId: string;
	version: string;
	directProjects: string[];
	transitiveProjects: string[];
}

export interface GraphReport {
	nodes: GraphNode[];
	edges: GraphEdge[];
	architectureEdges: GraphEdge[];
	evidence: UsageEvidence[];
	packages: PackageSummary[];
	solution: string;
	analyzedAt: string;
	architectureAvailable: boolean;
}

export type GraphView = "architecture" | "dependency";

export function filterGraph(
	report: GraphReport,
	view: GraphView,
	query: string,
	showDirect: boolean,
	showTransitive: boolean,
): { nodes: GraphNode[]; edges: GraphEdge[] } {
	const search = query.trim().toLowerCase();
	if (view === "architecture") {
		const nodes = report.nodes.filter(
			(node) =>
				node.type === "project" && node.label.toLowerCase().includes(search),
		);
		const ids = new Set(nodes.map((node) => node.id));
		return {
			nodes,
			edges: report.architectureEdges.filter(
				(edge) => ids.has(edge.source) && ids.has(edge.target),
			),
		};
	}

	const edges = report.edges.filter(
		(edge) =>
			(edge.kind === "direct" && showDirect) ||
			(edge.kind === "transitive" && showTransitive),
	);
	const ids = new Set<string>();
	if (search) {
		for (const edge of edges) {
			if (
				edge.source.toLowerCase().includes(search) ||
				edge.target.toLowerCase().includes(search)
			) {
				ids.add(edge.source);
				ids.add(edge.target);
			}
		}
	}
	const nodes = report.nodes.filter(
		(node) =>
			!search || node.label.toLowerCase().includes(search) || ids.has(node.id),
	);
	const visible = new Set(nodes.map((node) => node.id));
	return {
		nodes,
		edges: edges.filter(
			(edge) => visible.has(edge.source) && visible.has(edge.target),
		),
	};
}
