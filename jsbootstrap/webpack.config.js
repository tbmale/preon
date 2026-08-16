module.exports = {
  mode: "production",
  entry: {
    main: ["./src/index.js"]
  },
  output: {
    filename: "preon.js",
    library: {
      name: "preon",
      type: "var",
    },
  }
};
