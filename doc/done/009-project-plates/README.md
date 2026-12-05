# Project plates

Currently, there is a consept of _Print projects_. A print project holds a _template_ or _pattern_ of a print, so it is easy to enter a consumption of spools. This concept has one weakness. Sometimes a project can consist of several _plates_. Each plate is a single print which can consist of several pre-defined spool types in case of multi-color print.

The target state is to have the ability to define one or more plates.

Currently, the model is:

* Print project
    * title
    * url
    * description
    * filament types where each type has
        * filament type
        * grams

The list of filament types is then the pattern to use for the print.


The target state:

* Print project
    * title
    * url
    * description
    * plates where each plate has
        * plate name (default name is "Plate 1")
            * filament types where each type has
            * filament type
            * grams

The pattern for the print is the plate of the project. On the list of spool events, it will be displayed as "project name :: plate 1". Currently, it is displayed as "project name".

The project can be eddited. Plates can be added, archived (once archived, they cannot be edited or printed from it), un-archive, deleted (only where is only archived plates). Plates can be renamed anytime. The list of plates in the project can be ordered. Use a standard drag&drop component. You can use a widely used nom package for that purpose. The list of plates will have a filter to include archived.

The detail of project displays all prints of the project (all project's plates, including archived).
The detail of plate displays all prints of the projet plate.

Newly, print projects (the page containing the print project will also display all prints of all print projects). I'm not sure how to display them side by side. It might be a switcher between the list of print projects and the list of prints. Maybe switcher of tabs with those two tables.