"use strict";

// Each entry also covers its subdomains ("reddit.com" covers "old.reddit.com").
const CATEGORIES = {
  social: {
    label: "Social",
    hint: "Reddit, Instagram, X, TikTok",
    sites: `reddit.com redd.it redditmedia.com redditstatic.com libreddit.it redlib.catsarch.com
      twitter.com x.com t.co nitter.net xcancel.com fxtwitter.com vxtwitter.com
      instagram.com threads.net threads.com facebook.com fb.com fb.watch tiktok.com
      snapchat.com tumblr.com pinterest.com bsky.app bsky.social mastodon.social
      9gag.com 4chan.org 4channel.org imgur.com ifunny.co buzzfeed.com boredpanda.com
      lemmy.world lemon8-app.com vk.com weibo.com xiaohongshu.com bereal.com`,
  },
  chat: {
    label: "Chat",
    hint: "Discord, Messenger, WhatsApp",
    sites: `discord.com discordapp.com discord.gg messenger.com web.whatsapp.com whatsapp.com
      web.telegram.org telegram.org t.me omegle.com ome.tv guilded.gg`,
  },
  youtube: {
    label: "YouTube",
    hint: "Turn off if you need lectures",
    sites: `youtube.com youtu.be youtube-nocookie.com invidious.io yewtu.be inv.nadeko.net
      piped.video piped.kavin.rocks`,
  },
  video: {
    label: "Streaming",
    hint: "Twitch, Netflix, Disney+",
    sites: `twitch.tv kick.com netflix.com disneyplus.com hulu.com primevideo.com max.com
      hbomax.com crunchyroll.com paramountplus.com peacocktv.com tubitv.com pluto.tv
      crave.ca dailymotion.com vimeo.com bilibili.com rumble.com tv.apple.com
      webtoons.com mangadex.org`,
  },
  games: {
    label: "Games",
    hint: "Steam, Roblox, Chess.com, .io games",
    sites: `steampowered.com steamcommunity.com epicgames.com roblox.com minecraft.net
      chess.com lichess.org poki.com crazygames.com coolmathgames.com miniclip.com
      kongregate.com newgrounds.com armorgames.com addictinggames.com y8.com kizi.com
      friv.com agame.com silvergames.com itch.io gog.com ea.com ubisoft.com battle.net
      blizzard.com playvalorant.com leagueoflegends.com riotgames.com xbox.com
      playstation.com nintendo.com geforcenow.com now.gg agar.io slither.io diep.io
      krunker.io shellshock.io skribbl.io gartic.io gartic.com garticphone.com
      surviv.io zombsroyale.io 1v1.lol paper-io.com hole-io.com wordle.net
      neal.fun geoguessr.com sporcle.com jklm.fun colonist.io boardgamearena.com
      cookieclicker.com orteil.dashnet.org monkeytype.com ign.com gamespot.com`,
    pattern: /games|unblocked/, // catches the many small game portals not listed
  },
};

for (const category of Object.values(CATEGORIES)) {
  category.sites = new Set(category.sites.split(/\s+/));
}

// Turns "https://www.Example.com/page" or "example.com" into "example.com".
function normalizeSite(input) {
  const text = String(input).trim().toLowerCase();
  if (!text) return null;
  try {
    const url = new URL(/^https?:\/\//.test(text) ? text : `http://${text}`);
    const host = url.hostname.replace(/\.+$/, "").replace(/^www\./, "");
    return /^[^.\s]+(\.[^.\s]+)+$/.test(host) ? host : null;
  } catch {
    return null;
  }
}

// Sees through pages that display another site: reader view, translation, archives.
function unwrapUrl(raw) {
  let text = raw.replace(/^view-source:/, "");
  for (let depth = 0; depth < 4; depth++) {
    let url;
    try {
      url = new URL(text);
    } catch {
      return null;
    }
    let inner = null;
    if (url.protocol === "about:" && url.pathname === "reader") {
      inner = url.searchParams.get("url");
    } else if (url.hostname.endsWith(".translate.goog")) {
      const host = url.hostname.slice(0, -".translate.goog".length);
      inner = `https://${host.replace(/--/g, "\0").replace(/-/g, ".").replace(/\0/g, "-")}/`;
    } else if (/^translate\.google\./.test(url.hostname)) {
      inner = url.searchParams.get("u");
    } else if (url.hostname === "web.archive.org") {
      const match = url.pathname.match(/^\/web\/[^/]+\/(.+)$/);
      if (match) inner = /^https?:/.test(match[1]) ? match[1] : `http://${match[1]}`;
    }
    if (!inner) return url;
    text = inner;
  }
  return null;
}

// config = { off: [category keys], custom: [domains] }
function isDistracting(raw, config) {
  const url = unwrapUrl(raw);
  if (!url || !/^https?:$/.test(url.protocol)) return false;
  const host = url.hostname.replace(/\.+$/, "");
  const active = Object.keys(CATEGORIES)
    .filter((key) => !config.off.includes(key))
    .map((key) => CATEGORIES[key]);
  if (active.some((category) => category.pattern?.test(host))) return true;
  const labels = host.split(".");
  for (let i = 0; i < labels.length - 1; i++) {
    const domain = labels.slice(i).join(".");
    if (config.custom.includes(domain)) return true;
    if (active.some((category) => category.sites.has(domain))) return true;
  }
  return false;
}
