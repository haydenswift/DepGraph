export interface OllamaSettings {
	enabled: boolean;
	model: string;
	endpoint: string;
}

export interface OllamaIntegration {
	saved: OllamaSettings | null;
	active: OllamaSettings | null;
	commandLineOverride: boolean;
}

export interface OllamaConnection {
	serverReachable: boolean;
	modelAvailable: boolean;
	inferenceTested: boolean;
}

export interface IntegrationConnection {
	id: string;
	type: "ollama";
	name: string | null;
	model: string;
	endpoint: string;
}

export interface IntegrationList {
	connections: IntegrationConnection[];
	activeId: string | null;
	active: OllamaSettings | null;
	commandLineOverride: boolean;
}

export interface ConnectionInput {
	type: "ollama";
	name: string | null;
	model: string;
	endpoint: string;
}

function isRecord(value: unknown): value is Record<string, unknown> {
	return typeof value === "object" && value !== null && !Array.isArray(value);
}

function isSettings(value: unknown): value is OllamaSettings {
	return (
		isRecord(value) &&
		typeof value.enabled === "boolean" &&
		typeof value.model === "string" &&
		typeof value.endpoint === "string"
	);
}

function isConnection(value: unknown): value is IntegrationConnection {
	return (
		isRecord(value) &&
		typeof value.id === "string" &&
		value.type === "ollama" &&
		(value.name === null || typeof value.name === "string") &&
		typeof value.model === "string" &&
		typeof value.endpoint === "string"
	);
}

async function request(
	token: string,
	path: string,
	method: "GET" | "PUT" | "POST" | "DELETE",
	body?: OllamaSettings | ConnectionInput,
	signal?: AbortSignal,
): Promise<unknown> {
	const response = await fetch(path, {
		method,
		headers: {
			"X-DepGraph-Token": token,
			...(body ? { "Content-Type": "application/json" } : {}),
		},
		body: body ? JSON.stringify(body) : undefined,
		signal,
	});
	const result: unknown = response.headers.get("content-type")?.includes("json")
		? await response.json()
		: null;
	if (!response.ok)
		throw new Error(
			isRecord(result) && typeof result.detail === "string"
				? result.detail
				: `Local service returned HTTP ${response.status}.`,
		);
	return result;
}

function connectionList(value: unknown): IntegrationList {
	if (
		!isRecord(value) ||
		!Array.isArray(value.connections) ||
		!value.connections.every(isConnection) ||
		!(value.activeId === null || typeof value.activeId === "string") ||
		!(value.active === null || isSettings(value.active)) ||
		typeof value.commandLineOverride !== "boolean"
	)
		throw new Error("Invalid integrations response.");
	return {
		connections: value.connections,
		activeId: value.activeId,
		active: value.active,
		commandLineOverride: value.commandLineOverride,
	};
}

export async function getIntegrations(
	token: string,
	signal?: AbortSignal,
): Promise<IntegrationList> {
	return connectionList(
		await request(token, "/api/integrations", "GET", undefined, signal),
	);
}

export async function saveConnection(
	token: string,
	input: ConnectionInput,
	id?: string,
): Promise<IntegrationConnection> {
	const value = await request(
		token,
		id ? `/api/integrations/${encodeURIComponent(id)}` : "/api/integrations",
		id ? "PUT" : "POST",
		input,
	);
	if (!isConnection(value)) throw new Error("Invalid connection response.");
	return value;
}

export async function activateConnection(
	token: string,
	id: string | null,
): Promise<IntegrationList> {
	return connectionList(
		await request(
			token,
			id
				? `/api/integrations/${encodeURIComponent(id)}/activation`
				: "/api/integrations/active",
			id ? "PUT" : "DELETE",
		),
	);
}

function integration(value: unknown): OllamaIntegration {
	if (
		!isRecord(value) ||
		!(value.saved === null || isSettings(value.saved)) ||
		!(value.active === null || isSettings(value.active)) ||
		typeof value.commandLineOverride !== "boolean"
	)
		throw new Error("Invalid integration response.");
	return {
		saved: value.saved,
		active: value.active,
		commandLineOverride: value.commandLineOverride,
	};
}

export async function getOllama(
	token: string,
	signal?: AbortSignal,
): Promise<OllamaIntegration> {
	return integration(
		await request(token, "/api/integrations/ollama", "GET", undefined, signal),
	);
}

export async function saveOllama(
	token: string,
	settings: OllamaSettings,
): Promise<OllamaIntegration> {
	return integration(
		await request(token, "/api/integrations/ollama", "PUT", settings),
	);
}

export async function testOllama(
	token: string,
	settings: OllamaSettings,
): Promise<OllamaConnection> {
	const value = await request(
		token,
		"/api/integrations/ollama/test",
		"POST",
		settings,
	);
	if (
		!isRecord(value) ||
		typeof value.serverReachable !== "boolean" ||
		typeof value.modelAvailable !== "boolean" ||
		typeof value.inferenceTested !== "boolean"
	)
		throw new Error("Invalid connection test response.");
	return {
		serverReachable: value.serverReachable,
		modelAvailable: value.modelAvailable,
		inferenceTested: value.inferenceTested,
	};
}
