import { afterEach, describe, expect, it, vi } from "vitest";
import { getOllama, saveOllama, testOllama } from "./integrations";

afterEach(() => vi.unstubAllGlobals());

describe("Ollama integration API", () => {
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
