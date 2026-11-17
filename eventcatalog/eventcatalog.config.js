/** @type {import('@eventcatalog/core/bin/eventcatalog.config').Config} */
export default {
  title: 'Core Banking Architecture',
  tagline:
    'Source-grounded architecture and message catalog for a synthetic, local-only core banking example.',
  organizationName: 'Core Banking Example',
  theme: 'sunset',
  // EventCatalog also uses this as Astro's site origin for link validation.
  homepageLink: 'http://localhost:18089',
  editUrl: 'https://github.com/bradjolicoeur/wolverine-bc-example/edit/main/eventcatalog',
  // Supports static or server. Static renders a static site, server renders a server side rendered site
  // large catalogs may benefit from server side rendering
  output: 'static',
  // By default set to false, add true to get urls ending in /
  trailingSlash: false,
  // Change to make the base url of the site different, by default https://{website}.com/docs,
  // changing to /company would be https://{website}.com/company/docs,
  base: '/',
  // Resource search is the default lightweight search. Change this to { type: 'indexed' }
  // to enable full-content search. Indexed search requires running a build to generate the index.
  search: {
    type: 'resource',
  },
  // Customize the navigation for your docs sidebar.
  // read more at https://eventcatalog.dev/docs/development/customization/customize-sidebars/documentation-sidebar
  navigation: {
    pages: ['list:top-level-domains', 'list:top-level-diagrams', 'list:all'],
  },
  mermaid: {
    enableSupportForElkLayout: true,
    iconPacks: ['logos'],
  },
  rss: {
    enabled: false,
    limit: 15,
  },
  visualiser: {
    enabled: true,
    channels: {
      renderMode: 'flat',
    },
    architectureGraph: {
      enabled: true,
    },
  },
  // Customize the logo, add your logo to public/ folder
  logo: {
    alt: 'Core Banking Example',
    text: 'Core Banking',
  },
  // This lets you copy markdown contents from EventCatalog to your clipboard
  // Including schemas for your events and services
  llmsTxt: {
    enabled: true,
  },
  // Architecture reference: every build writes architecture.html to your build output, your whole
  // catalog as one HTML file you can share, attach or host. Uncomment this to turn it off.
  // exports: {
  //   html: { enabled: false },
  // },
  // required random generated id used by eventcatalog
  cId: '6125f0a0-29be-4c89-b1e8-a9ca56e2d027',
  // required by eventcatalog
  tsd: 1794268949031,
};
