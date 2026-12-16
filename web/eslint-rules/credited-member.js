/**
 * Every credit of a member goes through MemberName, or creditedName for plain text, so the role appears wherever a
 * member is credited while community profiles are off (vision: "only the username, optional profile picture, and role
 * wherever the member is credited"). This rule reports reading `username` from a credited member: any value whose type
 * carries both `role` and `pictureImageId`, such as MemberRef or an audit entry's actor. A comparison or a search key
 * that is not shown as a credit (an equality comparison is never one) is allowed with an eslint-disable comment that says
 * why. Member directory entries and profiles, which carry a display name, show the role themselves and are no credits.
 */
const ALLOWED_FILES = [
  /[\\/]components[\\/]MemberName\.tsx$/,
  /[\\/]components[\\/]creditedName\.ts$/,
];

/** @type {import('eslint').Rule.RuleModule} */
export default {
  meta: {
    type: 'problem',
    docs: {
      description:
        'Credit members through MemberName or creditedName, never by their bare username.',
    },
    messages: {
      bareCredit:
        'Credit this member with <MemberName member={…} /> or creditedName(…), so the role shows while community profiles are off.',
    },
    schema: [],
  },
  create(context) {
    if (ALLOWED_FILES.some((pattern) => pattern.test(context.filename))) return {};
    const services = context.sourceCode.parserServices;
    if (!services?.program || !services.esTreeNodeToTSNodeMap) return {};
    const checker = services.program.getTypeChecker();
    const isCredit = (node) => {
      const type = checker.getTypeAtLocation(services.esTreeNodeToTSNodeMap.get(node));
      const parts = type.isUnion() ? type.types : [type];
      return parts.some(
        (part) =>
          part.getProperty('username') &&
          part.getProperty('role') &&
          part.getProperty('pictureImageId') &&
          // A member directory entry or profile shows the display name and the role on its own page; it is no credit.
          !part.getProperty('displayName'),
      );
    };
    return {
      MemberExpression(node) {
        if (
          node.computed ||
          node.property.type !== 'Identifier' ||
          node.property.name !== 'username'
        )
          return;
        // Comparing a credited member with the viewer shows nothing.
        const parent = node.parent.type === 'ChainExpression' ? node.parent.parent : node.parent;
        if (parent.type === 'BinaryExpression' && ['===', '!=='].includes(parent.operator)) return;
        if (isCredit(node.object)) context.report({ node, messageId: 'bareCredit' });
      },
      VariableDeclarator(node) {
        // `const { username } = reviewer` reads the bare username as well.
        if (node.id.type !== 'ObjectPattern' || !node.init) return;
        const named = node.id.properties.some(
          (property) =>
            property.type === 'Property' &&
            property.key.type === 'Identifier' &&
            property.key.name === 'username',
        );
        if (named && isCredit(node.init))
          context.report({ node: node.id, messageId: 'bareCredit' });
      },
    };
  },
};
