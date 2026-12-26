import { once } from "node:events";
import { createServer } from "node:http";
import { createInterface } from "node:readline";
import { context } from "esbuild";

const port = Number(process.argv[2]);
if (!Number.isInteger(port) || port < 0 || port > 65535) {
	throw new Error("Preview port must be between 0 and 65535.");
}

process.stdin.on("end", () => process.exit(0));
const input = createInterface({ input: process.stdin, crlfDelay: Infinity });
const [line] = await once(input, "line");
const graphJson = JSON.stringify(JSON.parse(line)).replaceAll("<", "\\u003c");

const clients = new Set();
let bundle;
let buildError;

function broadcast(event, data = "") {
	for (const client of clients) {
		client.write(`event: ${event}\ndata: ${JSON.stringify(data)}\n\n`);
	}
}

const builder = await context({
	entryPoints: ["src/main.tsx"],
	bundle: true,
	format: "iife",
	target: ["es2022"],
	define: { "process.env.NODE_ENV": '"development"' },
	outfile: "generated/preview.js",
	write: false,
	plugins: [
		{
			name: "preview-reload",
			setup(build) {
				build.onEnd((result) => {
					if (result.errors.length > 0) {
						buildError = result.errors.map((error) => error.text).join("\n");
						broadcast("build-error", buildError);
						return;
					}

					const js = result.outputFiles?.find((file) =>
						file.path.endsWith(".js"),
					);
					const css = result.outputFiles?.find((file) =>
						file.path.endsWith(".css"),
					);
					if (!js || !css) {
						buildError =
							"Preview build did not produce both JavaScript and CSS.";
						broadcast("build-error", buildError);
						return { errors: [{ text: buildError }] };
					}

					const next = {
						js: Buffer.from(js.contents),
						css: Buffer.from(css.contents),
					};
					const changedJs = bundle && !bundle.js.equals(next.js);
					const changedCss = bundle && !bundle.css.equals(next.css);
					bundle = next;
					buildError = undefined;
					broadcast("clear-error");
					if (changedJs) broadcast("reload");
					else if (changedCss) broadcast("css");
				});
			},
		},
	],
});

await builder.rebuild();
await builder.watch();

const html = `<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>DepGraph Development Preview</title>
  <link id="preview-css" rel="stylesheet" href="/app.css">
</head>
<body>
  <div id="root"></div>
  <script type="application/json" id="depgraph-data">${graphJson}</script>
  <script defer src="/app.js"></script>
  <script>
    const events = new EventSource("/events");
    let connected = false;
    events.onopen = () => { if (connected) location.reload(); connected = true; };
    events.addEventListener("reload", () => location.reload());
    events.addEventListener("css", () => {
      document.getElementById("preview-css").href = "/app.css?v=" + Date.now();
    });
    events.addEventListener("build-error", (event) => {
      let banner = document.getElementById("preview-build-error");
      if (!banner) {
        banner = document.createElement("pre");
        banner.id = "preview-build-error";
        banner.style.cssText = "position:fixed;inset:0;z-index:9999;overflow:auto;margin:0;padding:2rem;background:#450a0a;color:white;white-space:pre-wrap";
        document.body.append(banner);
      }
      banner.textContent = "Preview build failed:\\n" + JSON.parse(event.data);
    });
    events.addEventListener("clear-error", () => document.getElementById("preview-build-error")?.remove());
  </script>
</body>
</html>`;

const server = createServer((request, response) => {
	const address = server.address();
	const host =
		address && typeof address !== "string" ? `127.0.0.1:${address.port}` : "";
	if (request.headers.host !== host) {
		response.writeHead(403).end("Forbidden");
		return;
	}
	if (request.method !== "GET") {
		response.writeHead(405, { Allow: "GET" }).end("Method not allowed");
		return;
	}

	const path = new URL(request.url, `http://${host}`).pathname;
	response.setHeader("Cache-Control", "no-store");
	if (path === "/events") {
		response.writeHead(200, {
			"Content-Type": "text/event-stream",
			Connection: "keep-alive",
		});
		response.write(": connected\n\n");
		clients.add(response);
		if (buildError)
			response.write(
				`event: build-error\ndata: ${JSON.stringify(buildError)}\n\n`,
			);
		request.on("close", () => clients.delete(response));
	} else if (path === "/") {
		response
			.writeHead(200, { "Content-Type": "text/html; charset=utf-8" })
			.end(html);
	} else if (path === "/app.js") {
		response
			.writeHead(200, { "Content-Type": "text/javascript; charset=utf-8" })
			.end(bundle.js);
	} else if (path === "/app.css") {
		response
			.writeHead(200, { "Content-Type": "text/css; charset=utf-8" })
			.end(bundle.css);
	} else {
		response.writeHead(404).end("Not found");
	}
});

await new Promise((resolve, reject) => {
	server.once("error", reject);
	server.listen(port, "127.0.0.1", resolve);
});
console.log(`Development preview: http://127.0.0.1:${server.address().port}/`);
