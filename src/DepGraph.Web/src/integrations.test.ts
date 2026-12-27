import { afterEach, describe, expect, it, vi } from "vitest";
import {
	activateConnection,
	getIntegrations,
	getOllama,
	saveConnection,
	saveOllama,
	testOllama,
} from "./integrations";

afterEach(() => vi.unstubAllGlobals());

describe("Ollama integration API", () => {
	it("creates and activates separate connections", async () => {
		const connection = {
			id: "one",
			type: "ollama" as const,
			name: null,
			model: "model",
			endpoint: "http://127.0.0.1:11434",
		};
		const state = {
			connections: [connection],
			activeId: "one",
			active: { enabled: true, model: "model", endpoint: connection.endpoint },
			commandLineOverride: false,
		};
		const fetch = vi
			.fn()
			.mockResolvedValueOnce(Response.json(connection))
			.mockResolvedValueOnce(Response.json(state));
		vi.stubGlobal("fetch", fetch);
		const { id: _, ...input } = connection;
		await expect(saveConnection("token", input)).resolves.toEqual(connection);
		await expect(activateConnection("token", "one")).resolves.toEqual(state);
		expect(fetch).toHaveBeenNthCalledWith(
			1,
			"/api/integrations",
			expect.objectContaining({ method: "POST", body: JSON.stringify(input) }),
		);
		expect(fetch).toHaveBeenNthCalledWith(
			2,
			"/api/integrations/one/activation",
			expect.objectContaining({ method: "PUT" }),
		);
	});

	it("rejects malformed connection lists", async () => {
		vi.stubGlobal(
			"fetch",
			vi.fn().mockResolvedValue(
				Response.json({
					connections: [{ id: "one", type: "ollama" }],
					activeId: "one",
					active: null,
					commandLineOverride: false,
				}),
			),
		);
		await expect(getIntegrations("token")).rejects.toThrow(
			"Invalid integrations response.",
		);
	});

	it("saves settings using the dashboard token", async () => {
		const settings = {
			enabled: true,
			model: "model",
			endpoint: "http://127.0.0.1:11434",
		};
		const fetch = vi.fn();
		fetch.mockResolvedValue(
			Response.json({
				saved: settings,
				active: settings,
				commandLineOverride: false,
			}),
		);
		vi.stubGlobal("fetch", fetch);
		expect((await saveOllama("token", settings)).active).toEqual(settings);
		expect(fetch).toHaveBeenCalledWith(
			"/api/integrations/ollama",
			expect.objectContaining({
				method: "PUT",
				headers: {
					"X-DepGraph-Token": "token",
					"Content-Type": "application/json",
				},
				body: JSON.stringify(settings),
			}),
		);
	});

	it("surfaces API errors and rejects malformed status", async () => {
		vi.stubGlobal(
			"fetch",
			vi
				.fn()
				.mockResolvedValueOnce(
					Response.json({ detail: "Invalid endpoint." }, { status: 400 }),
				)
				.mockResolvedValueOnce(Response.json({ active: null })),
		);
		await expect(getOllama("token")).rejects.toThrow("Invalid endpoint.");
		await expect(getOllama("token")).rejects.toThrow(
			"Invalid integration response.",
		);
	});

	it("reports model availability separately from inference", async () => {
		const fetch = vi.fn();
		fetch.mockResolvedValue(
			Response.json({
				serverReachable: true,
				modelAvailable: false,
				inferenceTested: false,
			}),
		);
		vi.stubGlobal("fetch", fetch);
		await expect(
			testOllama("token", {
				enabled: true,
				model: "missing",
				endpoint: "http://127.0.0.1:11434",
			}),
		).resolves.toEqual({
			serverReachable: true,
			modelAvailable: false,
			inferenceTested: false,
		});
	});
});
