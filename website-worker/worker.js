const CANONICAL_HOST = "releasehub.judekwong.com";
const REDIRECT_HOST = "release-hub.judekwong.com";

function withSecurityHeaders(response) {
  const headers = new Headers(response.headers);
  headers.set("X-Content-Type-Options", "nosniff");
  headers.set("Referrer-Policy", "strict-origin-when-cross-origin");
  headers.set("X-Frame-Options", "DENY");
  headers.set("Permissions-Policy", "camera=(), microphone=(), geolocation=(), payment=()");
  headers.set("Strict-Transport-Security", "max-age=31536000");
  return new Response(response.body, {
    status: response.status,
    statusText: response.statusText,
    headers,
  });
}

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    const host = url.hostname.toLowerCase();

    if (host === REDIRECT_HOST) {
      const target = new URL(url.pathname + url.search, `https://${CANONICAL_HOST}`);
      return withSecurityHeaders(Response.redirect(target.toString(), 301));
    }

    if (url.protocol === "http:") {
      const target = new URL(url.pathname + url.search, `https://${CANONICAL_HOST}`);
      return withSecurityHeaders(Response.redirect(target.toString(), 301));
    }

    const response = await env.ASSETS.fetch(request);
    return withSecurityHeaders(response);
  },
};
