export const enrollmentLifetime = 120_000;

// Only the server can use the local Headscale admin API. No proxying arbitrary
// methods or paths, and never follow redirects with the management credential.
export function openHeadscale({ endpoint, apiKey, userId, controlUrl }) {
  const local = new URL(endpoint);
  if (local.origin !== endpoint || local.protocol !== 'http:' || local.hostname !== '127.0.0.1' ||
      !apiKey || typeof userId !== 'string' || !/^[1-9]\d*$/.test(userId) ||
      new URL(controlUrl).origin !== controlUrl || !controlUrl.startsWith('https://')) {
    throw Error('Invalid Headscale settings');
  }

  async function api(path, method = 'GET', body) {
    const response = await fetch(endpoint + '/api/v1/' + path, {
      method, redirect: 'error', signal: AbortSignal.timeout(5000),
      headers: { authorization: 'Bearer ' + apiKey, 'content-type': 'application/json' },
      body: body && JSON.stringify(body),
    });
    if (method === 'DELETE' && response.status === 404) return;
    if (!response.ok) throw Error('Headscale unavailable');
    if (method !== 'DELETE') return response.json();
  }

  // A node ID or owner match alone is insufficient. Require this server's
  // exact single-use ticket and a new node created within its validity window.
  // In particular, never delete an older node reauthenticated with a new key.
  function matches(node, { keyId, expires }) {
    const key = node?.preAuthKey;
    const created = Date.parse(node?.createdAt);
    return /^[1-9]\d*$/.test(node?.id) && String(node.user?.id) === userId &&
      key && String(key.id) === keyId && (!key.user || String(key.user.id) === userId) &&
      !key.reusable && !key.ephemeral && Date.parse(key.expiration) === expires && expires <= Date.now() &&
      created >= expires - enrollmentLifetime && created <= expires &&
      (!key.createdAt || created >= Date.parse(key.createdAt)) &&
      (node.registerMethod === 'REGISTER_METHOD_AUTH_KEY' || node.registerMethod === 1);
  }

  return {
    controlUrl,
    async issue(expires) {
      const { preAuthKey } = await api('preauthkey', 'POST', {
        user: userId, expiration: new Date(expires).toISOString(), reusable: false, ephemeral: false,
      });
      if (!preAuthKey?.key || !/^[1-9]\d*$/.test(preAuthKey.id) || preAuthKey.reusable || preAuthKey.used ||
          preAuthKey.ephemeral || String(preAuthKey.user?.id) !== userId) throw Error('Invalid enrollment');
      return { id: String(preAuthKey.id), key: preAuthKey.key };
    },
    async nodes() {
      const { nodes } = await api('node');
      return (nodes ?? []).filter(n => String(n.user?.id) === userId &&
        (!n.expiry || n.expiry.startsWith('0001-') || Date.parse(n.expiry) > Date.now()))
        .map(n => ({
          id: String(n.id), keyId: n.preAuthKey?.id ? String(n.preAuthKey.id) : null, online: n.online === true,
          address: n.ipAddresses?.find(ip => ip.startsWith('100.')), lastSeen: n.lastSeen,
        }));
    },
    async orphans(tickets) {
      const { nodes } = await api('node');
      if (!Array.isArray(nodes)) throw Error('Headscale unavailable');
      const byKey = new Map();
      for (const node of nodes) {
        const id = String(node.preAuthKey?.id);
        byKey.set(id, byKey.has(id) ? null : node);
      }
      const result = new Map();
      for (const ticket of tickets) {
        const node = byKey.get(ticket.keyId);
        if (node && matches(node, ticket)) result.set(ticket.keyId, String(node.id));
      }
      return result;
    },
    async confirmOrphan(id, ticket) {
      if (!/^[1-9]\d*$/.test(id)) throw Error('Invalid node ID');
      const { node } = await api('node/' + id);
      return String(node?.id) === id && matches(node, ticket);
    },
    async remove(id) {
      if (!/^[1-9]\d*$/.test(id)) throw Error('Invalid node ID');
      await api('node/' + id, 'DELETE');
    },
  };
}
