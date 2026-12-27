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

async function request(
	token: string,
	path: string,
	method: "GET" | "PUT" | "POST",
	body?: OllamaSettings,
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
