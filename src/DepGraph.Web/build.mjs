import { build } from "esbuild";

await build({
	entryPoints: ["src/main.tsx"],
	bundle: true,
	format: "iife",
	target: ["es2022"],
	minify: true,
	define: { "process.env.NODE_ENV": '"production"' },
	outfile: "generated/app.js",
});
