import { NavLink } from 'react-router';

export const PROFILE_PATH = '/admin/catalog/profile';
export const REQUIREMENTS_PATH = '/admin/catalog/requirements';

/** Administration → Catalog: the metadata profile and the share's requirements for new records. */
export function CatalogNav() {
  return (
    <nav className="catalog-nav" aria-label="Catalog administration">
      <NavLink to={PROFILE_PATH} className="catalog-nav-link">
        Metadata profile
      </NavLink>
      <NavLink to={REQUIREMENTS_PATH} className="catalog-nav-link">
        Requirements
      </NavLink>
    </nav>
  );
}
