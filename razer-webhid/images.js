const DASHBOARD_ROOT = "https://apps.razer.com/synapse/products/";
const COVER_ROOT = "https://app-assets.razer.com/files/synapse/devices/";
const REQUEST_TIMEOUT = 6000;
const FAILURE_TTL = 60_000;
const cache = new Map();

function dashboardImage(productId, layoutId) {
  return `${DASHBOARD_ROOT}${productId}/ui/${productId}_0/PluginImages/${productId}_0_${layoutId}_dashboard1x.png`;
}

function coverImage(productId) {
  return `${COVER_ROOT}${productId}/cover.png`;
}

export function imageCandidates(productId, coverId = productId, category = "") {
  const id = Number(coverId) || Number(productId);
  if (!id) return [];
  const layouts = category === "keyboard" || category === "system" ? [1, 0] : [0, 1];
  return [
    { kind: "dashboard", url: dashboardImage(id, layouts[0]) },
    { kind: "dashboard", url: dashboardImage(id, layouts[1]) },
    { kind: "cover", url: coverImage(id) },
  ];
}

function probeImage(url) {
  return new Promise((resolve) => {
    const image = new Image();
    let settled = false;
    const finish = (loaded) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      image.onload = null;
      image.onerror = null;
      resolve(loaded);
    };
    const timer = setTimeout(() => finish(false), REQUEST_TIMEOUT);
    image.onload = () => finish(true);
    image.onerror = () => finish(false);
    image.referrerPolicy = "no-referrer";
    image.decoding = "async";
    image.src = url;
  });
}

export async function resolveDeviceImage(productId, coverId = productId, category = "") {
  const key = String(productId);
  const cached = cache.get(key);
  const now = Date.now();
  if (cached?.state === "loaded") return cached.value;
  if (cached?.state === "failed" && now - cached.at < FAILURE_TTL) return null;
  if (cached?.promise) return cached.promise;

  const promise = (async () => {
    for (const candidate of imageCandidates(productId, coverId, category)) {
      if (await probeImage(candidate.url)) {
        const value = { url: candidate.url, kind: candidate.kind };
        cache.set(key, { state: "loaded", value, at: Date.now() });
        return value;
      }
    }
    cache.set(key, { state: "failed", at: Date.now() });
    return null;
  })();

  cache.set(key, { state: "loading", promise, at: now });
  return promise;
}
