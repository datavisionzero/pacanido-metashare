import { NavLink } from 'react-router';

/** Administration → Metadata Profile, the path the vision names. */
export const PROFILE_PATH = '/admin/metadata-profile';
export const REQUIREMENTS_PATH = '/admin/catalog/requirements';

/** Links between Administration → Metadata Profile and the share's requirements for new records. */
export function CatalogNav() {
  return (
    <nav className="catalog-nav" aria-label="Catalog administration">
      <NavLink to={PROFILE_PATH} className="catalog-nav-link">
        Metadata Profile
      </NavLink>
      <NavLink to={REQUIREMENTS_PATH} className="catalog-nav-link">
        Requirements
      </NavLink>
    </nav>
  );
}
