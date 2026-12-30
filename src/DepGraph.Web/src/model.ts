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

export interface ProjectAnalysisOutcome {
	name: string;
	path: string | null;
	status: "analyzed" | "skipped";
	reason: string | null;
	packageAssetsPresent: boolean | null;
}

export interface AnalysisHealth {
	projectOutcomes: ProjectAnalysisOutcome[];
	restoreWarnings: string[];
}

export interface DependencyNode {
	key: string;
	name: string;
	version: string;
	type: "package" | "project";
}

export interface DependencyGraph {
	project: string;
	projectPath: string;
	target: string;
	nodes: DependencyNode[];
	roots: string[];
	edges: { source: string; target: string }[];
	warnings: string[];
}

export interface VulnerabilityFinding {
	packageId: string;
	version: string;
	projectPath: string;
	framework: string;
	severity: string;
	advisory: string;
}

export interface VulnerabilityAudit {
	checkedAt: string;
	sourceCount: number;
	findings: VulnerabilityFinding[];
	error: string | null;
	source?: string | null;
	datasetUpdatedAt?: string | null;
}

export interface GraphReport {
	schemaVersion: 1;
	nodes: GraphNode[];
	edges: GraphEdge[];
	architectureEdges: GraphEdge[];
	evidence: UsageEvidence[];
	packages: PackageSummary[];
	workspaceWarnings: string[];
	workspaceWarningsAvailable: boolean;
	analysisHealth: AnalysisHealth | null;
	dependencyGraphs: DependencyGraph[] | null;
	vulnerabilityAudit?: VulnerabilityAudit | null;
	solution: string;
	analyzedAt: string;
	architectureAvailable: boolean;
}

export type GraphView = "architecture" | "dependency";

export class GraphReportError extends Error {}

function isRecord(value: unknown): value is Record<string, unknown> {
	return typeof value === "object" && value !== null && !Array.isArray(value);
}

function isStringArray(value: unknown): value is string[] {
	return (
		Array.isArray(value) && value.every((item) => typeof item === "string")
	);
}

function isGraphNode(value: unknown): value is GraphNode {
	return (
		isRecord(value) &&
		typeof value.id === "string" &&
		typeof value.label === "string" &&
		(value.type === "project" || value.type === "package") &&
		(value.packageId === null || typeof value.packageId === "string") &&
		(value.version === null || typeof value.version === "string")
	);
}

function isGraphEdge(value: unknown): value is GraphEdge {
	return (
		isRecord(value) &&
		typeof value.source === "string" &&
		typeof value.target === "string" &&
		(value.kind === "direct" ||
			value.kind === "transitive" ||
			value.kind === "project-reference")
	);
}

function isUsageEvidence(value: unknown): value is UsageEvidence {
	return (
		isRecord(value) &&
		typeof value.packageId === "string" &&
		typeof value.projectName === "string" &&
		typeof value.file === "string" &&
		typeof value.line === "number" &&
		Number.isInteger(value.line) &&
		value.line > 0 &&
		typeof value.symbol === "string" &&
		typeof value.confidence === "string" &&
		typeof value.isDirect === "boolean"
	);
}

function isPackageSummary(value: unknown): value is PackageSummary {
	return (
		isRecord(value) &&
		typeof value.packageId === "string" &&
		typeof value.version === "string" &&
		isStringArray(value.directProjects) &&
		isStringArray(value.transitiveProjects)
	);
}

function isAnalysisHealth(value: unknown): value is AnalysisHealth {
	if (
		!isRecord(value) ||
		!Array.isArray(value.projectOutcomes) ||
		!isStringArray(value.restoreWarnings)
	)
		return false;
	return value.projectOutcomes.every(
		(project: unknown) =>
			isRecord(project) &&
			typeof project.name === "string" &&
			project.name.trim().length > 0 &&
			(project.path === null ||
				(typeof project.path === "string" && project.path.trim().length > 0)) &&
			((project.status === "analyzed" &&
				typeof project.path === "string" &&
				project.reason === null &&
				typeof project.packageAssetsPresent === "boolean") ||
				(project.status === "skipped" &&
					typeof project.reason === "string" &&
					project.reason.trim().length > 0 &&
					project.packageAssetsPresent === null)),
	);
}

function isDependencyGraph(value: unknown): value is DependencyGraph {
	if (
		!isRecord(value) ||
		typeof value.project !== "string" ||
		!value.project.trim() ||
		typeof value.projectPath !== "string" ||
		!value.projectPath.trim() ||
		typeof value.target !== "string" ||
		!value.target.trim() ||
		!Array.isArray(value.nodes) ||
		!value.nodes.every(
			(node: unknown) =>
				isRecord(node) &&
				typeof node.key === "string" &&
				!!node.key.trim() &&
				typeof node.name === "string" &&
				!!node.name.trim() &&
				typeof node.version === "string" &&
				!!node.version.trim() &&
				(node.type === "package" || node.type === "project"),
		) ||
		!isStringArray(value.roots) ||
		!Array.isArray(value.edges) ||
		!isStringArray(value.warnings) ||
		!value.warnings.every((warning) => !!warning.trim())
	)
		return false;
	const keys = new Set(
		value.nodes.map((node: DependencyNode) => node.key.toLowerCase()),
	);
	return (
		keys.size === value.nodes.length &&
		value.roots.every((root) => keys.has(root.toLowerCase())) &&
		value.edges.every(
			(edge: unknown) =>
				isRecord(edge) &&
				typeof edge.source === "string" &&
				typeof edge.target === "string" &&
				keys.has(edge.source.toLowerCase()) &&
				keys.has(edge.target.toLowerCase()),
		)
	);
}

function isVulnerabilityAudit(value: unknown): value is VulnerabilityAudit {
	if (
		!isRecord(value) ||
		typeof value.checkedAt !== "string" ||
		!Number.isFinite(Date.parse(value.checkedAt)) ||
		typeof value.sourceCount !== "number" ||
		!Number.isInteger(value.sourceCount) ||
		value.sourceCount < 0 ||
		(value.source != null &&
			(typeof value.source !== "string" || !value.source.trim())) ||
		(value.datasetUpdatedAt != null &&
			(typeof value.datasetUpdatedAt !== "string" ||
				!Number.isFinite(Date.parse(value.datasetUpdatedAt)))) ||
		(value.error !== null &&
			(typeof value.error !== "string" || !value.error.trim())) ||
		!Array.isArray(value.findings)
	)
		return false;
	return value.findings.every((finding: unknown) => {
		if (
			!isRecord(finding) ||
			!["packageId", "version", "projectPath", "framework", "severity"].every(
				(key) => typeof finding[key] === "string" && !!finding[key].trim(),
			) ||
			typeof finding.advisory !== "string"
		)
			return false;
		try {
			const url = new URL(finding.advisory);
			return (
				(url.protocol === "https:" || url.protocol === "http:") &&
				!url.username &&
				!url.password
			);
		} catch (error) {
			if (error instanceof TypeError) return false;
			throw error;
		}
	});
}

export function parseGraphReport(text: string): GraphReport {
	let value: unknown;
	try {
		value = JSON.parse(text);
	} catch (error) {
		if (error instanceof SyntaxError)
			throw new GraphReportError("Report data is not valid JSON.", {
				cause: error,
			});
		throw error;
	}
	if (!isRecord(value))
		throw new GraphReportError("Report data must be an object.");
	if (value.schemaVersion !== 1)
		throw new GraphReportError(
			"Unsupported report schema version. Generate a new report.",
		);
	if (
		!Array.isArray(value.nodes) ||
		!value.nodes.every(isGraphNode) ||
		!Array.isArray(value.edges) ||
		!value.edges.every(isGraphEdge) ||
		!Array.isArray(value.architectureEdges) ||
		!value.architectureEdges.every(isGraphEdge) ||
		!Array.isArray(value.evidence) ||
		!value.evidence.every(isUsageEvidence) ||
		!Array.isArray(value.packages) ||
		!value.packages.every(isPackageSummary) ||
		!isStringArray(value.workspaceWarnings) ||
		typeof value.workspaceWarningsAvailable !== "boolean" ||
		(value.analysisHealth !== null &&
			!isAnalysisHealth(value.analysisHealth)) ||
		(value.dependencyGraphs != null &&
			(!Array.isArray(value.dependencyGraphs) ||
				!value.dependencyGraphs.every(isDependencyGraph))) ||
		(value.vulnerabilityAudit != null &&
			!isVulnerabilityAudit(value.vulnerabilityAudit)) ||
		typeof value.solution !== "string" ||
		typeof value.analyzedAt !== "string" ||
		typeof value.architectureAvailable !== "boolean"
	) {
		throw new GraphReportError(
			"Report data is incomplete or invalid. Run analysis again.",
		);
	}
	return {
		schemaVersion: 1,
		nodes: value.nodes,
		edges: value.edges,
		architectureEdges: value.architectureEdges,
		evidence: value.evidence,
		packages: value.packages,
		workspaceWarnings: value.workspaceWarnings,
		workspaceWarningsAvailable: value.workspaceWarningsAvailable,
		analysisHealth: value.analysisHealth,
		dependencyGraphs: value.dependencyGraphs ?? null,
		...(value.vulnerabilityAudit === undefined
			? {}
			: { vulnerabilityAudit: value.vulnerabilityAudit }),
		solution: value.solution,
		analyzedAt: value.analyzedAt,
		architectureAvailable: value.architectureAvailable,
	};
}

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
