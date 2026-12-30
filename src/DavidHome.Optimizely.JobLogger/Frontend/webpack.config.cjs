const path = require('path');
const MonacoWebpackPlugin = require('monaco-editor-webpack-plugin');
const MiniCssExtractPlugin = require('mini-css-extract-plugin');

module.exports = {
  mode: 'production',
  entry: {
    joblogger: path.resolve(__dirname, 'src/index.js'),
    'joblogger-status': path.resolve(__dirname, 'src/status.js')
  },
  output: {
    path: path.resolve(__dirname, '../ClientResources'),
    filename: '[name].js',
    chunkFilename: '[name].[contenthash].js',
    publicPath: 'auto',
    globalObject: 'self',
    clean: true
  },
  module: {
    rules: [
      { test: /\.css$/, use: [MiniCssExtractPlugin.loader, 'css-loader'] },
      { test: /\.ttf$/, type: 'asset/resource' }
    ]
  },
  plugins: [
    new MiniCssExtractPlugin({ filename: '[name].css' }),
    new MonacoWebpackPlugin({ languages: [], filename: 'editor.worker.js', monacoEditorPath: path.resolve(__dirname, 'node_modules/monaco-editor') })
  ],
  performance: { hints: false }
};
